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
/// Deux bulles soudées sans trait entre elles : une seule zone blanche, donc une seule détection.
/// Avant, la traduction était écrite d'un bloc, à cheval sur les deux.
/// </summary>
public class DoubleBubbleTests(ITestOutputHelper output)
{
    /// <summary>Bulles ovales (centre, demi-axes) réunies en une seule silhouette, avec leurs lignes de texte.</summary>
    private static Mat Draw(Size size, params (Point Center, Size Axes, string[] Lines)[] bubbles)
    {
        using var img = new Mat(size, MatType.CV_8UC3, new Scalar(150, 120, 90));
        foreach (var b in bubbles) img.Ellipse(b.Center, b.Axes, 0, 0, 360, Scalar.All(0), 6, LineTypes.AntiAlias);
        foreach (var b in bubbles) img.Ellipse(b.Center, b.Axes, 0, 0, 360, Scalar.All(255), -1, LineTypes.AntiAlias);
        foreach (var b in bubbles)
            for (var i = 0; i < b.Lines.Length; i++)
            {
                if (b.Lines[i].Length == 0) continue; // ligne vide entre deux paragraphes
                var w = Cv2.GetTextSize(b.Lines[i], HersheyFonts.HersheySimplex, 0.7, 2, out _).Width;
                var y = b.Center.Y + 6 + (int)((i - (b.Lines.Length - 1) / 2.0) * 27);
                img.PutText(b.Lines[i], new Point(b.Center.X - w / 2, y), HersheyFonts.HersheySimplex, 0.7, Scalar.All(0), 2, LineTypes.AntiAlias);
            }
        // Reste de la page autour : une bulle n'en occupe qu'une petite partie.
        return img.CopyMakeBorder(0, 700, 0, 600, BorderTypes.Constant, new Scalar(150, 120, 90));
    }

    // Proportions de la page signalée par David : bulle 1 en haut à gauche, bulle 2 en bas à droite.
    private static readonly string[] Lines1 = ["THAT IS RIGHT, PLEASE", "CONSIDER OUR FEELINGS", "WE ARE DIFFERENT"];
    private static readonly string[] Lines2 = ["ONCE THIS IS OVER", "WE STILL NEED TO", "RESUME TRAINING"];

    private static Mat Diagonal() => Draw(new Size(760, 480),
        (new Point(290, 160), new Size(240, 110), Lines1), (new Point(440, 310), new Size(220, 105), Lines2));

    private static Box Single(Mat img) => Assert.Single(new ContourBubbleDetector().Detect(img)).Box;

    [Fact]
    public void Double_bulle_en_diagonale_donne_deux_cadres()
    {
        using var img = Diagonal();
        var boxes = DoubleBubble.Split(img, Single(img));
        foreach (var b in boxes) output.WriteLine(b.ToString());
        Assert.Equal(2, boxes.Count);
        Assert.True(boxes[0].IoU(new Box(50, 50, 480, 220)) > 0.85);
        Assert.True(boxes[1].IoU(new Box(220, 205, 440, 210)) > 0.85);
    }

    [Fact]
    public void Cadres_deja_separes_ne_sont_pas_recoupes()
    {
        using var img = Diagonal();
        foreach (var box in DoubleBubble.Split(img, Single(img)))
            Assert.Equal(box, Assert.Single(DoubleBubble.Split(img, box)));
    }

    [Fact]
    public void Doubles_bulles_cote_a_cote_ou_l_une_sous_l_autre()
    {
        using var side = Draw(new Size(900, 320), (new Point(240, 160), new Size(200, 110), ["WHERE ARE YOU", "GOING NOW"]),
            (new Point(610, 160), new Size(200, 110), ["I WILL BE", "RIGHT BACK"]));
        Assert.Equal(2, DoubleBubble.Split(side, Single(side)).Count);
        using var stacked = Draw(new Size(600, 520), (new Point(300, 150), new Size(200, 105), ["WHERE ARE YOU", "GOING NOW"]),
            (new Point(310, 340), new Size(180, 105), ["I WILL BE", "RIGHT BACK"]));
        Assert.Equal(2, DoubleBubble.Split(stacked, Single(stacked)).Count);
    }

    [Fact]
    public void Triple_bulle_donne_trois_cadres()
    {
        using var img = Draw(new Size(900, 700), (new Point(260, 150), new Size(200, 105), ["WHERE ARE YOU", "GOING NOW"]),
            (new Point(400, 320), new Size(200, 105), ["I WILL BE", "RIGHT BACK"]), (new Point(260, 490), new Size(200, 105), ["DO NOT WAIT", "FOR ME"]));
        Assert.Equal(3, DoubleBubble.Split(img, Single(img)).Count);
    }

    [Fact]
    public void Bulle_simple_meme_avec_une_queue_ou_deux_paragraphes_reste_entiere()
    {
        // Deux paragraphes nettement séparés dans un seul ovale.
        using var paragraphs = Draw(new Size(620, 460), (new Point(310, 230), new Size(250, 180), ["WHERE ARE YOU", "GOING NOW", "", "I WILL BE", "RIGHT BACK"]));
        Assert.Single(DoubleBubble.Split(paragraphs, Single(paragraphs)));

        // Grosse queue : un étranglement, mais aucun texte dedans.
        using var tail = Draw(new Size(620, 460), (new Point(310, 160), new Size(230, 110), Lines1));
        tail.FillPoly([[new Point(280, 255), new Point(350, 255), new Point(400, 400)]], Scalar.All(255));
        Assert.Single(DoubleBubble.Split(tail, Single(tail)));
    }

    [Theory]
    [InlineData("bulle-herissee.png")]
    [InlineData("bord-de-case.png")]
    [InlineData("webtoon-page.png")]
    public void Vraies_bulles_simples_jamais_coupees(string fixture)
    {
        using var img = Cv2.ImRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture));
        Assert.False(img.Empty());
        var boxes = new ContourBubbleDetector().Detect(img).Select(d => d.Box).Append(new Box(0, 0, img.Width, img.Height));
        foreach (var box in boxes)
        {
            var parts = DoubleBubble.Split(img, box);
            output.WriteLine($"{box} -> {string.Join(" + ", parts)}");
            Assert.Single(parts);
        }
    }

    [Fact]
    public void Analyse_puis_rendu_chaque_traduction_reste_dans_sa_bulle()
    {
        using var engine = Paddle();
        if (engine is null) return; // modèles absents (lancer tools/telecharger-modeles.ps1)
        var path = Path.Combine(Path.GetTempPath(), $"autotrad-double-{Guid.NewGuid():N}.png");
        using (var img = Diagonal()) img.SaveImage(path);
        try
        {
            using var pipeline = new TranslationPipeline(new ContourBubbleDetector(), engine, new ManualTranslator(),
                new OpenCvTextEraser(), new TextRenderer(new TextStyle(), []));
            var page = pipeline.Analyze(path);
            Assert.Equal(2, page.Bubbles.Count);
            Assert.Equal(string.Join(" ", Lines1), page.Bubbles[0].SourceText.Replace('\n', ' '));
            Assert.Equal(string.Join(" ", Lines2), page.Bubbles[1].SourceText.Replace('\n', ' '));

            page.Bubbles[0].TranslatedText = "C'est vrai, pense un peu à nous, on n'est pas comme toi.";
            page.Bubbles[1].TranslatedText = "Une fois ce combat terminé, on devra quand même reprendre l'entraînement.";
            var png = pipeline.RenderPng(page, onlyValidated: false);
            if (Environment.GetEnvironmentVariable("AUTOTRAD_APERCU") is { Length: > 0 } dir)
                File.WriteAllBytes(Path.Combine(dir, "double.png"), png);
            using var rendered = Cv2.ImDecode(png, ImreadModes.Grayscale);
            // Rien d'écrit dans la bande entre les deux blocs : un blanc net sépare les deux textes.
            using var neck = new Mat(rendered, new Rect(300, 226, 160, 12));
            using var dark = neck.Threshold(120, 255, ThresholdTypes.BinaryInv);
            Assert.Equal(0, Cv2.CountNonZero(dark));
        }
        finally { File.Delete(path); }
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
}
