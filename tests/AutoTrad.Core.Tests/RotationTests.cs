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

/// <summary>Cadres pivotés : texte penché lu, effacé et réécrit avec le même angle.</summary>
[Collection("FreeTextPage")] // image de test partagée avec FreeTextTests
public class RotationTests
{
    private const double Slant = 25;
    private static readonly Box Frame = new(120, 190, 360, 120);

    /// <summary>Page avec une bulle rectangulaire penchée de 25° (sens horaire) et une ligne de texte.</summary>
    private static string MakePage(out Mat page)
    {
        page = new Mat(new Size(600, 500), MatType.CV_8UC3, new Scalar(90, 140, 190));
        for (var i = 0; i < 600; i += 41) page.Line(new Point(i, 0), new Point(600 - i, 500), new Scalar(30, 30, 30), 3);

        using var bubble = new Mat(new Size(Frame.Width, Frame.Height), MatType.CV_8UC3, Scalar.White);
        bubble.Rectangle(new Rect(2, 2, Frame.Width - 4, Frame.Height - 4), Scalar.Black, 3);
        const string line = "SLANTED TEXT";
        var size = Cv2.GetTextSize(line, HersheyFonts.HersheyDuplex, 1.1, 2, out _);
        bubble.PutText(line, new Point((Frame.Width - size.Width) / 2, (Frame.Height + size.Height) / 2),
            HersheyFonts.HersheyDuplex, 1.1, Scalar.Black, 2, LineTypes.AntiAlias);

        // OpenCV : angle positif = sens anti-horaire ; nos cadres : positif = sens horaire.
        using var m = Cv2.GetRotationMatrix2D(new Point2f(Frame.Width / 2f, Frame.Height / 2f), -Slant, 1);
        m.Set(0, 2, m.At<double>(0, 2) + Frame.X);
        m.Set(1, 2, m.At<double>(1, 2) + Frame.Y);
        using var warped = new Mat();
        using var mask = new Mat();
        using var ones = new Mat(bubble.Size(), MatType.CV_8UC1, Scalar.All(255));
        Cv2.WarpAffine(bubble, warped, m, page.Size(), InterpolationFlags.Cubic);
        Cv2.WarpAffine(ones, mask, m, page.Size(), InterpolationFlags.Nearest);
        warped.CopyTo(page, mask);

        var path = Path.Combine(Path.GetTempPath(), $"autotrad-rot-{Guid.NewGuid():N}.png");
        page.SaveImage(path);
        return path;
    }

    [Fact]
    public void Geometry_RoundTrips()
    {
        var corners = RotatedPatch.Corners(Frame, 90);
        // À 90°, le cadre 360x120 devient 120x360 autour du même centre.
        var bbox = RotatedPatch.BoundingBox(Frame, 90);
        Assert.InRange(bbox.Width, 119, 121);
        Assert.InRange(bbox.Height, 359, 361);
        Assert.Equal(4, corners.Length);

        var union = RotatedPatch.Union([(Frame, Slant)], Slant);
        Assert.InRange(union.X, Frame.X - 1, Frame.X + 1);
        Assert.InRange(union.Y, Frame.Y - 1, Frame.Y + 1);
        Assert.InRange(union.Width, Frame.Width - 1, Frame.Width + 1);
        Assert.InRange(union.Height, Frame.Height - 1, Frame.Height + 1);

        Assert.Equal(-170, RotatedPatch.NormalizeAngle(190), 6);
        Assert.False(RotatedPatch.IsRotated(360));
    }

    [Fact]
    public void Reread_StraightensSlantedText_BeforeOcr()
    {
        var path = MakePage(out var page);
        page.Dispose();
        try
        {
            var ocr = new CapturingOcr();
            using var pipeline = NewPipeline(ocr);
            var doc = new PageDocument { ImagePath = path, Width = 600, Height = 500 };
            var bubble = new Bubble { Bounds = Frame, Angle = Slant, Kind = BubbleKind.Bubble, Edited = true };
            doc.Bubbles.Add(bubble);

            pipeline.Reread(doc, [bubble]);
            var straight = ocr.LastTextBox;
            Assert.True(straight.Width > 200, $"texte trop court : {straight}");
            Assert.True(straight.Height < 50, $"le texte n'est pas redressé : {straight}");

            // Le même cadre sans rotation voit une ligne penchée, bien plus haute.
            bubble.Angle = 0;
            bubble.Bounds = RotatedPatch.BoundingBox(Frame, Slant).Clamp(600, 500);
            bubble.Edited = true;
            pipeline.Reread(doc, [bubble]);
            Assert.True(ocr.LastTextBox.Height > 2 * straight.Height, $"{ocr.LastTextBox} vs {straight}");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Render_OnlyTouchesTheRotatedFrame()
    {
        var path = MakePage(out var original);
        try
        {
            using var pipeline = NewPipeline(new CapturingOcr());
            var doc = new PageDocument { ImagePath = path, Width = 600, Height = 500 };
            doc.Bubbles.Add(new Bubble { Bounds = Frame, Angle = Slant, SourceText = "SLANTED TEXT", TranslatedText = "PENCHÉ", Validated = true });
            using var rendered = Cv2.ImDecode(pipeline.RenderPng(doc), ImreadModes.Color);

            using var diff = new Mat();
            Cv2.Absdiff(original, rendered, diff);
            using var gray = diff.CvtColor(ColorConversionCodes.BGR2GRAY);
            using var changed = gray.Threshold(30, 255, ThresholdTypes.Binary);
            Assert.True(Cv2.CountNonZero(changed) > 200, "rien n'a été effacé ni écrit");

            // Tous les pixels modifiés sont dans le cadre pivoté.
            using var inside = new Mat(original.Size(), MatType.CV_8UC1, Scalar.All(0));
            var poly = RotatedPatch.Corners(Frame, Slant).Select(p => new Point((int)Math.Round(p.X), (int)Math.Round(p.Y))).ToArray();
            inside.FillConvexPoly(poly, Scalar.All(255));
            using var outside = new Mat();
            Cv2.BitwiseNot(inside, outside);
            Cv2.BitwiseAnd(changed, outside, changed);
            Assert.Equal(0, Cv2.CountNonZero(changed));
        }
        finally
        {
            original.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void Tesseract_ReadsSlantedText_IfAvailable()
    {
        var tessdata = new[] { "/usr/share/tesseract-ocr/5/tessdata", Path.Combine(AppContext.BaseDirectory, "models", "tessdata") }
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "eng.traineddata")));
        if (tessdata is null) return; // données d'OCR absentes (CI)
        TesseractOcrEngine engine;
        try { engine = new TesseractOcrEngine(tessdata); }
        catch (Exception) { return; } // bibliothèque native absente
        var path = MakePage(out var page);
        page.Dispose();
        try
        {
            using var pipeline = NewPipeline(engine);
            var doc = new PageDocument { ImagePath = path, Width = 600, Height = 500 };
            var bubble = new Bubble { Bounds = Frame, Angle = Slant, Kind = BubbleKind.Auto, Edited = true };
            doc.Bubbles.Add(bubble);
            pipeline.Reread(doc, [bubble]);
            Assert.Contains("SLANTED", bubble.SourceText.ToUpperInvariant());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Reread_WorksOnVeryTallStitchedPages()
    {
        // Pages fusionnées : plus de 32 767 px de haut, au-delà de la limite de WarpAffine sur l'image entière.
        var path = MakePage(out var small);
        try
        {
            using var tall = new Mat(new Size(600, 40000), MatType.CV_8UC3, new Scalar(90, 140, 190));
            const int offset = 36000;
            using (var slot = new Mat(tall, new Rect(0, offset, 600, 500))) small.CopyTo(slot);
            tall.SaveImage(path);

            var ocr = new CapturingOcr();
            using var pipeline = NewPipeline(ocr);
            var doc = new PageDocument { ImagePath = path, Width = 600, Height = 40000 };
            var bubble = new Bubble { Bounds = Frame with { Y = Frame.Y + offset }, Angle = Slant, Kind = BubbleKind.Bubble, Edited = true };
            doc.Bubbles.Add(bubble);
            pipeline.Reread(doc, [bubble]);
            Assert.True(ocr.LastTextBox.Width > 200 && ocr.LastTextBox.Height < 50, $"{ocr.LastTextBox}");

            bubble.TranslatedText = "PENCHÉ";
            bubble.Validated = true;
            Assert.NotEmpty(pipeline.RenderPng(doc));
        }
        finally
        {
            small.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void Angle_IsSavedWithTheProject()
    {
        var file = Path.Combine(Path.GetTempPath(), $"autotrad-rot-{Guid.NewGuid():N}.json");
        try
        {
            PageDocument.SaveProject(file, [new PageDocument { Bubbles = [new Bubble { Bounds = Frame, Angle = -12.5 }] }]);
            Assert.Equal(-12.5, PageDocument.LoadProject(file)[0].Bubbles[0].Angle);
        }
        finally { File.Delete(file); }
    }

    private static TranslationPipeline NewPipeline(IOcrEngine ocr) =>
        new(new ContourBubbleDetector(), ocr, new NoTranslator(), new OpenCvTextEraser(), new TextRenderer());

    private sealed class CapturingOcr : IOcrEngine
    {
        public Rect LastTextBox { get; private set; }
        public string Recognize(Mat crop, Mat? textMask = null)
        {
            if (textMask is not null) LastTextBox = Cv2.BoundingRect(textMask);
            return "TEXT";
        }
    }

    private sealed class NoTranslator : ITranslator
    {
        public string Name => "aucun";
        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, TranslationOptions options, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(texts.ToList());
    }
}
