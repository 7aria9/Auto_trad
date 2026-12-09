using AutoTrad.Core.Analysis;
using AutoTrad.Core.Detection;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;
using OpenCvSharp;
using Xunit.Abstractions;

namespace AutoTrad.Core.Tests;

/// <summary>
/// Deux bulles qui se chevauchent par un coin : le rectangle de la seconde contient la fin du texte de la première.
/// Avant, l'OCR lisait tout le rectangle et mettait la dernière ligne de la bulle 1 au début de la bulle 2.
/// </summary>
public class OverlapTests(ITestOutputHelper output)
{
    // Bulle 1 en haut à gauche, bulle 2 dessinée par-dessus, en bas à droite.
    internal static readonly Rect Bubble1 = new(20, 20, 440, 240);
    internal static readonly Rect Bubble2 = new(300, 180, 330, 210);

    private sealed class FixedDetector(params Rect[] boxes) : IBubbleDetector
    {
        public IReadOnlyList<(Box Box, float Confidence)> Detect(Mat image) =>
            boxes.Select(r => (new Box(r.X, r.Y, r.Width, r.Height), 1f)).ToList();
    }

    private static void DrawBubble(Mat img, Rect r, Scalar fill)
    {
        var center = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
        var axes = new Size(r.Width / 2, r.Height / 2);
        img.Ellipse(center, axes, 0, 0, 360, fill, -1, LineTypes.AntiAlias);
        img.Ellipse(center, axes, 0, 0, 360, Scalar.All(0), 4, LineTypes.AntiAlias);
    }

    /// <summary>Ligne de texte ; <paramref name="x"/> null = centrée sur <paramref name="centerX"/>.</summary>
    private static void Line(Mat img, string text, int? x, int y, int centerX = 0)
    {
        var size = Cv2.GetTextSize(text, HersheyFonts.HersheySimplex, 0.8, 2, out _);
        img.PutText(text, new Point(x ?? centerX - size.Width / 2, y), HersheyFonts.HersheySimplex, 0.8, Scalar.All(0), 2, LineTypes.AntiAlias);
    }

    /// <param name="separated">true : la bulle 2 a son propre contour noir par-dessus la bulle 1 ;
    /// false : les deux intérieurs blancs se rejoignent (bulles « fusionnées », sans trait entre elles).</param>
    internal static Mat Create(bool separated)
    {
        var img = new Mat(new Size(660, 420), MatType.CV_8UC3, new Scalar(150, 170, 190));
        DrawBubble(img, Bubble1, Scalar.All(255));
        DrawBubble(img, Bubble2, Scalar.All(255));
        if (!separated)
        {
            // Pas de trait entre les deux bulles : on repeint en blanc les deux intérieurs, un peu rétrécis.
            foreach (var r in new[] { Bubble1, Bubble2 })
                img.Ellipse(new Point(r.X + r.Width / 2, r.Y + r.Height / 2), new Size(r.Width / 2 - 4, r.Height / 2 - 4),
                    0, 0, 360, Scalar.All(255), -1, LineTypes.AntiAlias);
        }
        Line(img, "I REALLY CANNOT", null, 110, 240);
        Line(img, "BELIEVE THAT YOU", null, 165, 240);
        Line(img, "CAME BACK HOME", 95, 222);    // fin de la bulle 1 : déborde dans le rectangle de la bulle 2
        Line(img, "WHERE WERE YOU", null, 270, 465);
        Line(img, "ALL THIS TIME", null, 320, 465);
        return img;
    }

    private static PaddleOcrEngine? Paddle()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var models = Path.Combine(dir.FullName, "models", "paddleocr");
            if (File.Exists(Path.Combine(dir.FullName, "AutoTrad.sln")))
                return PaddleOcrEngine.ModelsExist(models) ? new PaddleOcrEngine(models) : null;
        }
        return null;
    }

    private const string Text1 = "I REALLY CANNOT BELIEVE THAT YOU CAME BACK HOME";
    private const string Text2 = "WHERE WERE YOU ALL THIS TIME";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Bulles_qui_se_chevauchent_gardent_chacune_leur_texte(bool separated)
    {
        using var engine = Paddle();
        if (engine is null) return; // modèles absents (lancer tools/telecharger-modeles.ps1)
        var path = Path.Combine(Path.GetTempPath(), $"autotrad-chevauchement-{separated}-{Guid.NewGuid():N}.png");
        using (var img = Create(separated)) img.SaveImage(path);
        try
        {
            using var pipeline = new TranslationPipeline(new FixedDetector(Bubble1, Bubble2), engine, new ManualTranslator(),
                new OpenCvTextEraser(), new TextRenderer(new TextStyle(), []));
            var page = pipeline.Analyze(path);
            foreach (var b in page.Bubbles) output.WriteLine($"{b.Index} {b.Bounds} : {b.SourceText.Replace('\n', ' ')}");
            Assert.Equal(2, page.Bubbles.Count);
            Assert.Equal(Text1, Flat(page.Bubbles[0].SourceText));
            Assert.Equal(Text2, Flat(page.Bubbles[1].SourceText));

            // Cadre retouché à la main puis relu : même résultat, la bulle voisine est prise en compte.
            foreach (var b in page.Bubbles) { b.SourceText = ""; b.Edited = true; }
            pipeline.Reread(page, page.Bubbles);
            Assert.Equal(Text1, Flat(page.Bubbles[0].SourceText));
            Assert.Equal(Text2, Flat(page.Bubbles[1].SourceText));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Cadre_serre_sur_la_bulle_2_ne_reprend_pas_la_fin_de_la_bulle_1()
    {
        using var engine = Paddle();
        if (engine is null) return;
        using var img = Create(separated: true);
        // Cadre tracé autour du texte de la bulle 2 seulement : l'agrandissement automatique retrouve la bulle,
        // mais ne doit pas aller chercher les lettres de la bulle 1.
        using var shape = BubbleShape.Analyze(img, new Box(355, 245, 220, 85));
        using var crop = new Mat(img, new Rect(shape.Bounds.X, shape.Bounds.Y, shape.Bounds.Width, shape.Bounds.Height));
        Assert.Equal(Text2, Flat(engine.Recognize(crop, shape.TextMask)));
    }

    /// <summary>Pixels sombres de la ligne « CAME BACK HOME » (fin de la bulle 1).</summary>
    private static int LastLineOfBubble1(Mat img)
    {
        using var roi = new Mat(img, new Rect(90, 195, 250, 35));
        using var gray = roi.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var dark = gray.Threshold(100, 255, ThresholdTypes.BinaryInv);
        return Cv2.CountNonZero(dark);
    }

    [Fact]
    public void Effacer_la_bulle_2_ne_touche_pas_la_fin_de_la_bulle_1()
    {
        // Intérieurs fusionnés : sans attribution des lignes, la fin de la bulle 1 entrait dans le masque de la bulle 2.
        var path = Path.Combine(Path.GetTempPath(), $"autotrad-chevauchement-effacement-{Guid.NewGuid():N}.png");
        using (var img = Create(separated: false)) img.SaveImage(path);
        try
        {
            using var original = Cv2.ImRead(path);
            var before = LastLineOfBubble1(original);
            var page = new PageDocument { ImagePath = path, Width = original.Width, Height = original.Height };
            page.Bubbles.Add(new Bubble { Index = 1, Bounds = new Box(Bubble1.X, Bubble1.Y, Bubble1.Width, Bubble1.Height), SourceText = Text1 });
            page.Bubbles.Add(new Bubble { Index = 2, Bounds = new Box(Bubble2.X, Bubble2.Y, Bubble2.Width, Bubble2.Height),
                SourceText = Text2, TranslatedText = "OÙ ÉTAIS-TU ?", Validated = true });
            using var pipeline = new TranslationPipeline(new FixedDetector(), new ManualOcr(), new ManualTranslator(),
                new OpenCvTextEraser(), new TextRenderer(new TextStyle(), []));
            using var rendered = Cv2.ImDecode(pipeline.RenderPng(page), ImreadModes.Color);
            var after = LastLineOfBubble1(rendered);
            output.WriteLine($"fin de la bulle 1 : {before} px avant, {after} px après");
            Assert.True(after >= before * 0.95, $"la fin de la bulle 1 a été effacée ({before} -> {after} px)");
        }
        finally { File.Delete(path); }
    }

    private sealed class ManualOcr : IOcrEngine
    {
        public string Recognize(Mat bubbleCrop, Mat? textMask = null) => "";
    }

    [Fact]
    public void Claude_ne_recoit_pas_le_texte_de_la_bulle_voisine()
    {
        using var img = Create(separated: true);
        using var shape = BubbleShape.Analyze(img, new Box(Bubble2.X, Bubble2.Y, Bubble2.Width, Bubble2.Height));
        using var crop = new Mat(img, new Rect(shape.Bounds.X, shape.Bounds.Y, shape.Bounds.Width, shape.Bounds.Height));
        using var hidden = ClaudeVisionOcr.HideFarFromLetters(crop, shape.TextMask);
        Assert.NotNull(hidden);
        // Coin haut-gauche du cadre de la bulle 2 : « ME » de la bulle 1, repeint en blanc.
        using var corner = new Mat(hidden, new Rect(0, 15, 35, 30));
        using var gray = corner.CvtColor(ColorConversionCodes.BGR2GRAY);
        Assert.Equal(0, Cv2.CountNonZero(gray.Threshold(100, 255, ThresholdTypes.BinaryInv)));
        // Le texte de la bulle 2 est intact.
        Assert.Equal(CountMasked(crop, shape.TextMask), CountMasked(hidden, shape.TextMask));
    }

    private static int CountMasked(Mat img, Mat mask)
    {
        using var gray = img.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var dark = gray.Threshold(160, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(dark, mask, dark);
        return Cv2.CountNonZero(dark);
    }

    private static string Flat(string s) => string.Join(' ', s.Split((char[])['\n', ' '], StringSplitOptions.RemoveEmptyEntries));
}
