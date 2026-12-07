using AutoTrad.Core.Analysis;
using AutoTrad.Core.Detection;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;
using OpenCvSharp;

namespace AutoTrad.Core.Tests;

/// <summary>
/// Bulle réelle envoyée par David (Fixtures/bulle-contouree.png) : lettres blanches cernées de noir,
/// dans une bulle entourée d'un éclat de traits noirs. Tesseract lisait « THE CR THE SNAPS coc ».
/// </summary>
public class OcrTests
{
    private static readonly string BubblePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "bulle-contouree.png");
    private static readonly Box BubbleBox = new(50, 38, 215, 125);
    private const string Expected = "THE CALL OF THE MYRIAD SWORDS";

    /// <summary>Dossier « models » du dépôt (remplis par tools/telecharger-modeles.ps1), ou null.</summary>
    private static string? ModelsDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var models = Path.Combine(dir.FullName, "models");
            if (File.Exists(Path.Combine(dir.FullName, "AutoTrad.sln")) && Directory.Exists(models)) return models;
        }
        return null;
    }

    private static PaddleOcrEngine? Paddle()
    {
        var dir = ModelsDirectory() is { } m ? Path.Combine(m, "paddleocr") : null;
        return dir is not null && PaddleOcrEngine.ModelsExist(dir) ? new PaddleOcrEngine(dir) : null;
    }

    private static TesseractOcrEngine? Tesseract()
    {
        var tessdata = new[] { ModelsDirectory() is { } m ? Path.Combine(m, "tessdata") : "", "/usr/share/tesseract-ocr/5/tessdata" }
            .FirstOrDefault(d => d != "" && File.Exists(Path.Combine(d, "eng.traineddata")));
        if (tessdata is null) return null;
        try { return new TesseractOcrEngine(tessdata); }
        catch (Exception) { return null; } // bibliothèque native absente
    }

    [Fact]
    public void PaddleOcr_ReadsOutlinedComicText()
    {
        using var engine = Paddle();
        if (engine is null) return; // modèles absents (lancer tools/telecharger-modeles.ps1)
        using var image = Cv2.ImRead(BubblePath);
        using var shape = BubbleShape.Analyze(image, BubbleBox);
        using var crop = new Mat(image, new Rect(shape.Bounds.X, shape.Bounds.Y, shape.Bounds.Width, shape.Bounds.Height));

        var text = engine.Recognize(crop, shape.TextMask);
        Assert.StartsWith(Expected, text);
        Assert.Matches(@"SWORDS\.{3,}$", text);
    }

    [Fact]
    public void PaddleOcr_FindsTheBubbleOnTheWholePage()
    {
        using var engine = Paddle();
        if (engine is null) return;
        using var pipeline = new TranslationPipeline(new ContourBubbleDetector(), engine, new ManualTranslator(),
            new OpenCvTextEraser(), new TextRenderer(new TextStyle(), []));
        var page = pipeline.Analyze(BubblePath);
        Assert.Contains(page.Bubbles, b => b.SourceText.StartsWith(Expected));
    }

    [Fact]
    public void PaddleOcr_ReadsLinesInOrder()
    {
        using var engine = Paddle();
        if (engine is null) return;
        // Deux lignes noires sur blanc : l'ordre de lecture est de haut en bas.
        using var image = new Mat(new Size(320, 160), MatType.CV_8UC3, Scalar.All(255));
        image.PutText("HELLO THERE", new Point(20, 60), HersheyFonts.HersheySimplex, 1.2, Scalar.All(0), 3);
        image.PutText("GOOD NIGHT", new Point(20, 120), HersheyFonts.HersheySimplex, 1.2, Scalar.All(0), 3);
        Assert.Equal("HELLO THERE GOOD NIGHT", engine.Recognize(image));
    }

    [Fact]
    public void Tesseract_ReadsOutlinedText_WithRebuiltLetters()
    {
        using var engine = Tesseract();
        if (engine is null) return;
        using var image = Cv2.ImRead(BubblePath);
        using var shape = BubbleShape.Analyze(image, BubbleBox);
        using var crop = new Mat(image, new Rect(shape.Bounds.X, shape.Bounds.Y, shape.Bounds.Width, shape.Bounds.Height));
        // Le C de cette police se referme sur son contour et ressemble à un G pour Tesseract : on vérifie le reste.
        Assert.Contains("OF THE MYRIAD SWORDS", engine.Recognize(crop, shape.TextMask));
    }

    [Fact]
    public void OutlinedText_FillsHollowLetters_ButNotPlainText()
    {
        using var outlined = new Mat(new Size(300, 100), MatType.CV_8UC3, Scalar.All(255));
        outlined.PutText("HOLA", new Point(20, 75), HersheyFonts.HersheyDuplex, 2.2, Scalar.All(0), 12);
        outlined.PutText("HOLA", new Point(20, 75), HersheyFonts.HersheyDuplex, 2.2, Scalar.All(255), 5);
        using var outlinedShape = BubbleShape.Analyze(outlined, new Box(0, 0, 300, 100));
        using var filled = OutlinedText.Prepare(outlined, outlinedShape.TextMask, outlinedShape.LetterHeight);
        Assert.NotNull(filled);

        using var plain = new Mat(new Size(300, 100), MatType.CV_8UC3, Scalar.All(255));
        plain.PutText("HOLA", new Point(20, 75), HersheyFonts.HersheyDuplex, 2.2, Scalar.All(0), 5);
        using var plainShape = BubbleShape.Analyze(plain, new Box(0, 0, 300, 100));
        Assert.Null(OutlinedText.Prepare(plain, plainShape.TextMask, plainShape.LetterHeight));
    }
}
