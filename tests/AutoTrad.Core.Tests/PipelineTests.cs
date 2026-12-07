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

public class PipelineTests
{
    [Fact]
    public void ContourDetector_FindsBothBubbles_InReadingOrder()
    {
        using var img = SyntheticPage.Create();
        var found = new ContourBubbleDetector().Detect(img);

        Assert.Equal(2, found.Count);
        Assert.True(found[0].Box.IoU(ToBox(SyntheticPage.Bubble1)) > 0.8, $"bulle 1 : {found[0].Box}");
        Assert.True(found[1].Box.IoU(ToBox(SyntheticPage.Bubble2)) > 0.8, $"bulle 2 : {found[1].Box}");
    }

    [Fact]
    public void ContourDetector_WorksOnLongWebtoonStrip()
    {
        using var page = SyntheticPage.Create();
        using var strip = new Mat(new Size(page.Width, page.Height * 6), MatType.CV_8UC3, new Scalar(90, 140, 190));
        page.CopyTo(new Mat(strip, new Rect(0, page.Height * 4, page.Width, page.Height)));

        var found = new ContourBubbleDetector().Detect(strip);

        Assert.Equal(2, found.Count);
        Assert.All(found, f => Assert.True(f.Box.Y > page.Height * 4));
    }

    [Fact]
    public void ContourDetector_FindsBubbleThatMergesIntoWhiteGutter()
    {
        // Bulle sans contour côté marge : sa zone blanche touche la bande blanche qui traverse la page.
        using var img = new Mat(new Size(600, 700), MatType.CV_8UC3, new Scalar(90, 140, 190));
        img.Rectangle(new Rect(0, 300, 600, 60), Scalar.White, -1);
        img.Ellipse(new Point(300, 250), new Size(160, 90), 0, 0, 360, Scalar.White, -1);
        img.Ellipse(new Point(300, 250), new Size(160, 90), 0, 180, 360, Scalar.Black, 3);
        img.PutText("WHERE ARE", new Point(215, 235), HersheyFonts.HersheyDuplex, 0.8, Scalar.Black, 2);
        img.PutText("YOU GOING?", new Point(205, 270), HersheyFonts.HersheyDuplex, 0.8, Scalar.Black, 2);

        var found = new ContourBubbleDetector().Detect(img);

        var bubble = Assert.Single(found);
        Assert.InRange(bubble.Box.Y, 150, 175);
        Assert.InRange(bubble.Box.Bottom, 290, 305);
    }

    [Fact]
    public void Eraser_RemovesText_ButKeepsBubbleOutline()
    {
        using var img = SyntheticPage.Create();
        var r = SyntheticPage.Bubble1;
        using (var shape = BubbleShape.Analyze(img, ToBox(r))) new OpenCvTextEraser().Erase(img, shape);

        // Centre de la bulle : plus aucun pixel sombre.
        var inner = new Rect(r.X + r.Width / 4, r.Y + r.Height / 4, r.Width / 2, r.Height / 2);
        using var gray = new Mat(img, inner).CvtColor(ColorConversionCodes.BGR2GRAY);
        using var dark = gray.Threshold(160, 255, ThresholdTypes.BinaryInv);
        Assert.Equal(0, Cv2.CountNonZero(dark));

        // Le contour noir de la bulle (bord gauche, au milieu) est intact.
        var edge = img.At<Vec3b>(r.Y + r.Height / 2, r.X + 1);
        Assert.True(edge.Item0 < 80, $"contour effacé : {edge}");
    }

    [Fact]
    public async Task FullPipeline_AnalyzesTranslatesAndRenders()
    {
        var dir = Directory.CreateTempSubdirectory("autotrad");
        var input = Path.Combine(dir.FullName, "page 01.png");
        using (var img = SyntheticPage.Create()) img.SaveImage(input);

        var pipeline = new TranslationPipeline(
            new ContourBubbleDetector(), new FakeOcr(), new FakeTranslator(), new OpenCvTextEraser(), new TextRenderer());

        var page = pipeline.Analyze(input);
        Assert.Equal(2, page.Bubbles.Count);

        await pipeline.TranslateAsync(page, new TranslationOptions());
        Assert.All(page.Bubbles, b => Assert.StartsWith("FR:", b.TranslatedText));

        // Rien n'est validé : l'image rendue est identique à l'originale.
        var output = Path.Combine(dir.FullName, "out.png");
        pipeline.RenderToFile(page, output);
        using (var original = Cv2.ImRead(input))
        using (var unchanged = Cv2.ImRead(output))
            Assert.Equal(0, Cv2.Norm(original, unchanged, NormTypes.L1));

        foreach (var b in page.Bubbles) b.Validated = true;
        pipeline.RenderToFile(page, output);
        using (var original = Cv2.ImRead(input))
        using (var rendered = Cv2.ImRead(output))
            Assert.True(Cv2.Norm(original, rendered, NormTypes.L1) > 0);

        // Le projet se sauvegarde et se recharge.
        var project = Path.Combine(dir.FullName, "projet.json");
        PageDocument.SaveProject(project, [page]);
        var reloaded = PageDocument.LoadProject(project);
        Assert.Equal(page.Bubbles[1].Bounds, reloaded[0].Bubbles[1].Bounds);
        Assert.True(reloaded[0].Bubbles[0].Validated);
    }

    [Fact]
    public void ExpandInputs_SortsChapterPagesNaturally()
    {
        var dir = Directory.CreateTempSubdirectory("autotrad");
        foreach (var n in new[] { "10.png", "2.jpg", "1.webp", "notes.txt" }) File.WriteAllText(Path.Combine(dir.FullName, n), "");
        var files = TranslationPipeline.ExpandInputs([dir.FullName]).Select(Path.GetFileName);
        Assert.Equal(["1.webp", "2.jpg", "10.png"], files);
    }

    private static Box ToBox(Rect r) => new(r.X, r.Y, r.Width, r.Height);

    private sealed class FakeOcr : IOcrEngine
    {
        private int _n;
        public string Recognize(Mat crop, Mat? textMask = null) => $"LINE {Interlocked.Increment(ref _n)}";
    }

    private sealed class FakeTranslator : ITranslator
    {
        public string Name => "fake";
        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, TranslationOptions o, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(texts.Select(t => "FR: " + t).ToList());
    }

    private sealed class CountingEraser : ITextEraser
    {
        private readonly OpenCvTextEraser _inner = new();
        public int Calls;
        public void Erase(Mat image, BubbleShape shape) { Interlocked.Increment(ref Calls); _inner.Erase(image, shape); }
    }

    private sealed class SyncProgress(List<RenderProgress> list) : IProgress<RenderProgress>
    {
        public void Report(RenderProgress value) => list.Add(value);
    }

    [Fact]
    public async Task Rendu_suivi_bulle_par_bulle_annulable_et_effacement_garde_en_memoire()
    {
        var dir = Directory.CreateTempSubdirectory("autotrad");
        var input = Path.Combine(dir.FullName, "page.png");
        using (var img = SyntheticPage.Create()) img.SaveImage(input);
        var eraser = new CountingEraser();
        using var pipeline = new TranslationPipeline(new ContourBubbleDetector(), new FakeOcr(), new FakeTranslator(), eraser, new TextRenderer());
        var page = pipeline.Analyze(input);
        await pipeline.TranslateAsync(page, new TranslationOptions());

        var steps = new List<RenderProgress>();
        var first = pipeline.RenderPng(page, onlyValidated: false, new SyncProgress(steps));
        Assert.Equal(2, eraser.Calls);
        Assert.Equal(["Effacement bulle 1/2", "Effacement bulle 2/2", "Écriture des traductions"], steps.Select(p => p.Step));
        Assert.Equal(1.0, steps[^1].Fraction);

        // Nouvelle traduction : l'effacement n'est pas refait, et le résultat est le même qu'un rendu complet.
        page.Bubbles[0].TranslatedText = "AUTRE TEXTE";
        var second = pipeline.RenderPng(page, onlyValidated: false);
        Assert.Equal(2, eraser.Calls);
        using var fresh = new TranslationPipeline(new ContourBubbleDetector(), new FakeOcr(), new FakeTranslator(), new OpenCvTextEraser(), new TextRenderer());
        using (var a = Cv2.ImDecode(second, ImreadModes.Color))
        using (var b = Cv2.ImDecode(fresh.RenderPng(page, onlyValidated: false), ImreadModes.Color))
            Assert.Equal(0, Cv2.Norm(a, b, NormTypes.L1));

        // Cadre déplacé : cette bulle est effacée à nouveau.
        page.Bubbles[1].Bounds = page.Bubbles[1].Bounds with { X = page.Bubbles[1].Bounds.X - 2 };
        pipeline.RenderPng(page, onlyValidated: false);
        Assert.Equal(3, eraser.Calls);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => pipeline.RenderPng(page, onlyValidated: false, cancellationToken: cts.Token));
        Assert.Throws<OperationCanceledException>(() => pipeline.Export(page, dir.FullName, cancellationToken: cts.Token));
    }
}
