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
/// Page envoyée par David : trois bulles à demi transparentes au bord hérissé, posées sur un dessin. Tracées à la main,
/// leur contour ne prenait qu'un côté (ou aucun), et il fallait les laisser en texte libre pour les lire.
/// </summary>
public class TranslucentSpikyBubbleTests(ITestOutputHelper output)
{
    private static string PagePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "bulles-herissees-transparentes.jpg");
    private static Mat Page() => Cv2.ImRead(PagePath);

    // Bords relevés à l'œil sur la page.
    private static readonly Box Tree = new(26, 65, 377, 149), Night = new(441, 412, 359, 194), Logs = new(5, 955, 416, 164);

    public static TheoryData<string, Box, Box> Drawn => new()
    {
        { "arbre, large", new Box(5, 30, 420, 200), Tree },
        { "arbre, au bord", new Box(19, 48, 383, 163), Tree },
        { "arbre, texte seul", new Box(82, 88, 265, 112), Tree },
        { "nuit, large", new Box(423, 388, 377, 220), Night },
        { "nuit, texte seul", new Box(505, 448, 268, 135), Night },
        { "rondins, large", new Box(0, 920, 440, 212), Logs },
        { "rondins, texte seul", new Box(58, 972, 310, 138), Logs },
    };

    [Theory, MemberData(nameof(Drawn))]
    public void Trace_a_la_main_prend_toute_la_bulle(string name, Box drawn, Box expected)
    {
        using var img = Page();
        var box = Assert.Single(BubbleTracer.Snap(img, drawn));
        output.WriteLine($"{name} : {box}");
        Assert.True(box.IoU(expected) > 0.93, $"{box} / {expected}");
        Assert.True(FreeText.LooksLikeBubble(img, drawn));

        var contour = BubbleTracer.Trace(img, box, 0, BubbleKind.Bubble);
        Assert.NotNull(contour);
        Assert.True(contour!.Min(p => p.X) < 8 && contour!.Min(p => p.Y) < 8);
        Assert.True(contour!.Max(p => p.X) > box.Width - 8 && contour!.Max(p => p.Y) > box.Height - 8);
    }

    [Fact]
    public void Toutes_les_lettres_sont_trouvees_et_effacees()
    {
        using var img = Page();
        foreach (var (box, letters, text) in new[]
        {
            (Tree, 71, new Rect(95, 90, 220, 100)), (Night, 85, new Rect(530, 450, 220, 125)), (Logs, 100, new Rect(85, 975, 260, 125)),
        })
        {
            using var shape = BubbleShape.Analyze(img, box);
            output.WriteLine($"{box} : {shape.LetterCount} morceaux de lettres");
            Assert.True(shape.LetterCount >= letters * 0.8, $"{shape.LetterCount} lettres");
            Assert.False(shape.UniformBackground);
            new OpenCvTextEraser().Erase(img, shape);
            using var zone = new Mat(img, text);
            using var gray = zone.CvtColor(ColorConversionCodes.BGR2GRAY);
            using var dark = gray.Threshold(70, 255, ThresholdTypes.BinaryInv);
            Assert.True(Cv2.CountNonZero(dark) < 20, $"{Cv2.CountNonZero(dark)} pixels de texte restants");
        }
    }

    [Theory]
    [InlineData(330, 840, 220, 170)] // poules
    [InlineData(0, 200, 300, 200)]   // arbre
    [InlineData(0, 790, 300, 170)]   // rondins
    [InlineData(560, 800, 200, 230)] // visage
    public void Le_dessin_seul_n_est_pas_une_bulle(int x, int y, int w, int h)
    {
        using var img = Page();
        Assert.Null(SpikyOval.Find(img, new Box(x, y, w, h)));
    }

    /// <summary>La méthode choisie pour une bulle passe avant celle des Options, dans l'export comme dans l'aperçu.</summary>
    [Theory]
    [InlineData(EraseMethod.Auto, "options")]
    [InlineData(EraseMethod.Lama, "lama:redessine")]
    [InlineData(EraseMethod.OpenCv, "")]
    [InlineData(EraseMethod.Flat, "")]
    public void Effacement_choisi_pour_une_bulle(EraseMethod method, string expected)
    {
        var calls = new List<string>();
        using var pipeline = new TranslationPipeline(new ContourBubbleDetector(), new NoOcr(), new ManualTranslator(), new Spy("options", calls), new TextRenderer())
        {
            LamaEraser = new Spy("lama", calls),
        };
        var page = new PageDocument { ImagePath = PagePath, Width = 800, Height = 1132 };
        page.Bubbles.Add(new Bubble { Index = 1, Bounds = Tree, TranslatedText = "OUI", Eraser = method });
        pipeline.RenderPng(page, onlyValidated: false);
        Assert.Equal(expected, string.Join(",", calls));

        // Aperçu : changer de méthode refait l'effacement.
        page.Bubbles[0].Eraser = EraseMethod.OpenCv;
        var before = pipeline.RenderPreview(page).Pixels;
        page.Bubbles[0].Eraser = EraseMethod.Flat;
        Assert.False(before.AsSpan().SequenceEqual(pipeline.RenderPreview(page).Pixels));
    }

    [Fact]
    public void Fond_uni_repeint_d_une_seule_couleur()
    {
        using var img = Page();
        using var shape = BubbleShape.Analyze(img, Tree);
        new FlatTextEraser().Erase(img, shape);
        using var rows = new Mat(img, new Rect(shape.Bounds.X, shape.Bounds.Y, shape.Bounds.Width, shape.Bounds.Height));
        Cv2.MeanStdDev(rows, out _, out var std, shape.TextMask);
        Assert.True(std.Val0 < 0.01 && std.Val1 < 0.01 && std.Val2 < 0.01);
    }

    [Fact]
    public void Effacement_garde_dans_le_projet()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("autotrad").FullName, "projet.json");
        var page = new PageDocument();
        page.Bubbles.Add(new Bubble { Eraser = EraseMethod.OpenCv });
        PageDocument.SaveProject(path, [page]);
        Assert.Equal(EraseMethod.OpenCv, PageDocument.LoadProject(path)[0].Bubbles[0].Eraser);
    }

    private sealed class NoOcr : IOcrEngine
    {
        public string Recognize(Mat crop, Mat? textMask = null) => "";
    }

    private sealed class Spy(string name, List<string> calls) : ITextEraser
    {
        public void Erase(Mat image, BubbleShape shape) => calls.Add(name);
        public void Rebuild(Mat image, BubbleShape shape) => calls.Add(name + ":redessine");
    }
}
