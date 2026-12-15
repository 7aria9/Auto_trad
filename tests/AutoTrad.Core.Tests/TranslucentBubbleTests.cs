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
/// Autres cas envoyés par David. (1) Bulle un peu transparente posée à cheval sur la marge noire entre deux cases
/// et sur le dessin : la moitié gauche paraît gris clair, la droite blanche ; seule la droite était effacée.
/// (2) Bulle coupée par le bord gauche de la page, sur un dessin gris dont les traits (porte) se voient à travers :
/// trouvée comme texte libre à l'analyse, elle était effacée et écrite comme un titre (police des titres, en petit).
/// </summary>
public class TranslucentBubbleTests(ITestOutputHelper output)
{
    private static readonly string[] Lines = ["HELLO! I", "JUST MOVED IN", "NEXT DOOR."];

    private static void DrawText(Mat img, Point center, string[] lines, int[] baselines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            var size = Cv2.GetTextSize(lines[i], HersheyFonts.HersheyDuplex, 0.8, 2, out _);
            img.PutText(lines[i], new Point(center.X - size.Width / 2, baselines[i]), HersheyFonts.HersheyDuplex, 0.8, Scalar.All(0), 2, LineTypes.AntiAlias);
        }
    }

    private static void TranslucentBubble(Mat img, Point center, Size axes, double opacity)
    {
        using var mask = new Mat(img.Size(), MatType.CV_8UC1, Scalar.All(0));
        mask.Ellipse(center, axes, 0, 0, 360, Scalar.All(255), -1, LineTypes.AntiAlias);
        using var white = new Mat(img.Size(), MatType.CV_8UC3, Scalar.All(255));
        using var blend = new Mat();
        Cv2.AddWeighted(white, opacity, img, 1 - opacity, 0, blend);
        blend.CopyTo(img, mask);
        img.Ellipse(center, axes, 0, 0, 360, Scalar.All(0), 2, LineTypes.AntiAlias);
    }

    /// <summary>Marge noire à gauche (x &lt; 200), dessin clair à droite ; bulle à cheval sur les deux.</summary>
    internal static Mat CreateStep()
    {
        var img = new Mat(new Size(520, 360), MatType.CV_8UC3, Scalar.All(250));
        img.Rectangle(new Rect(0, 0, 200, 360), Scalar.All(0), -1);
        TranslucentBubble(img, new Point(240, 180), new Size(170, 110), 0.8);
        DrawText(img, new Point(240, 180), Lines, [150, 185, 220]);
        return img;
    }

    /// <summary>Bulle coupée par le bord gauche de l'image, sur un dessin gris foncé un peu dégradé.</summary>
    internal static Mat CreateClipped()
    {
        var img = new Mat(new Size(420, 300), MatType.CV_8UC3);
        for (var x = 0; x < img.Width; x++)
            img.Line(new Point(x, 0), new Point(x, img.Height - 1), Scalar.All(90 + x * 40 / img.Width));
        // Montants d'une porte : visibles en pâle à travers la bulle.
        foreach (var x in new[] { 22, 30, 300 }) img.Line(new Point(x, 0), new Point(x, img.Height - 1), Scalar.All(40), 2);
        TranslucentBubble(img, new Point(140, 150), new Size(190, 100), 0.92);
        DrawText(img, new Point(130, 150), ["I'M SICK", "OF TAKEOUT.", "MAYBE I SHOULD", "GO GROCERY"], [100, 135, 170, 205]);
        return img;
    }

    public static TheoryData<string, Box> Cases => new()
    {
        { "marge", new Box(66, 66, 348, 228) },
        { "marge-serre", new Box(90, 110, 300, 130) },
        { "coupee", new Box(6, 46, 300, 206) },
        { "coupee-bord", new Box(0, 50, 330, 200) },
    };

    /// <summary>Cadre tracé à la main sur une telle bulle : reconnu comme bulle, pas comme texte libre.</summary>
    [Theory, MemberData(nameof(Cases))]
    public void Reconnue_comme_bulle(string name, Box frame)
    {
        using var img = Create(name);
        Assert.True(FreeText.LooksLikeBubble(img, frame), name);
    }

    /// <summary>Cadre serré autour des premières lignes (comme un cadre de texte libre trouvé à l'analyse).</summary>
    private static readonly Box TightClipped = new(40, 82, 180, 100);

    [Fact]
    public void Bulle_coupee_cadre_serre_reconnue_comme_bulle()
    {
        using var img = CreateClipped();
        Assert.True(FreeText.LooksLikeBubble(img, TightClipped));
    }

    [Fact]
    public void Texte_libre_trouve_a_l_analyse_qui_est_une_bulle_devient_une_bulle()
    {
        var path = SavePage(CreateClipped());
        using var pipeline = new TranslationPipeline(new NoBubbles(), new FixedOcr(), new FixedTranslator(), new OpenCvTextEraser(), new TextRenderer())
        {
            FreeTextFinder = new FixedFinder(TightClipped),
        };
        var page = pipeline.Analyze(path);
        var bubble = Assert.Single(page.Bubbles);
        Assert.Equal(BubbleKind.Bubble, bubble.Kind);
        Assert.Equal("I'M SICK OF TAKEOUT", bubble.SourceText);
    }

    [Fact]
    public void Relecture_d_un_texte_libre_qui_est_une_bulle()
    {
        var path = SavePage(CreateClipped());
        using var pipeline = new TranslationPipeline(new NoBubbles(), new FixedOcr(), new FixedTranslator(), new OpenCvTextEraser(), new TextRenderer());
        var page = new PageDocument { ImagePath = path, Width = 420, Height = 300 };
        var found = new Bubble { Index = 1, Bounds = new Box(6, 46, 300, 206), Kind = BubbleKind.FreeText, Edited = true };
        var chosen = new Bubble { Index = 2, Bounds = new Box(6, 46, 300, 206), Kind = BubbleKind.FreeText, KindChosen = true, Edited = true };
        page.Bubbles.AddRange([found, chosen]);

        pipeline.Reread(page, [found, chosen]);

        Assert.Equal(BubbleKind.Bubble, found.Kind);     // cadre agrandi par David : relu comme une bulle
        Assert.Equal(BubbleKind.FreeText, chosen.Kind);  // type choisi à la main : gardé
    }

    private static string SavePage(Mat img)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("autotrad").FullName, "page.png");
        using (img) img.SaveImage(path);
        return path;
    }

    private sealed class NoBubbles : IBubbleDetector
    {
        public IReadOnlyList<(Box Box, float Confidence)> Detect(Mat image) => [];
    }

    private sealed class FixedFinder(Box box) : IFreeTextFinder
    {
        public IReadOnlyList<Box> Find(Mat page) => [box];
    }

    private sealed class FixedOcr : IOcrEngine
    {
        public string Recognize(Mat crop, Mat? textMask = null) => "I'M SICK OF TAKEOUT";
    }

    private sealed class FixedTranslator : ITranslator
    {
        public string Name => "fixe";
        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, TranslationOptions o, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(texts.ToList());
    }

    private static Mat Create(string name) => name.StartsWith("marge") ? CreateStep() : CreateClipped();

    [Theory, MemberData(nameof(Cases))]
    public void Tout_le_texte_est_efface(string name, Box frame)
    {
        using var img = Create(name);
        using var gray0 = img.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var before = gray0.Threshold(60, 255, ThresholdTypes.BinaryInv);
        using (var shape = BubbleShape.Analyze(img, frame))
        {
            output.WriteLine($"{name}: cadre {shape.Bounds}, intérieur {Cv2.BoundingRect(shape.Interior)}, {shape.LetterCount} lettres, uni {shape.UniformBackground}");
            new OpenCvTextEraser().Erase(img, shape);
        }
        img.SaveImage($"/tmp/dv/test-{name}.png");
        using var gray = img.CvtColor(ColorConversionCodes.BGR2GRAY);
        // Zone du texte (au centre de la bulle) : plus aucun pixel noir.
        var textZone = name.StartsWith("marge") ? new Rect(150, 120, 180, 110) : new Rect(40, 75, 180, 140);
        using var zone = new Mat(gray, textZone);
        using var dark = zone.Threshold(60, 255, ThresholdTypes.BinaryInv);
        output.WriteLine($"pixels noirs restants : {Cv2.CountNonZero(dark)}");
        Assert.True(Cv2.CountNonZero(dark) < 15, $"{Cv2.CountNonZero(dark)} pixels de texte restants");
    }
}
