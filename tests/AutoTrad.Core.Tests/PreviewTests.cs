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

/// <summary>Aperçu (F6) : après une retouche, seules les bulles modifiées sont refaites, avec le même résultat qu'un rendu complet.</summary>
public class PreviewTests
{
    [Fact]
    public async Task Apercu_ne_refait_que_les_bulles_modifiees()
    {
        var (pipeline, eraser, page) = await NewPageAsync();
        using var _ = pipeline;

        var first = pipeline.RenderPreview(page);
        Assert.Equal(2, first.RedrawnBubbles);
        Assert.Equal(2, eraser.Calls);
        AssertSameAsFullRender(page, first);

        // Rien n'a changé : rien n'est refait.
        Assert.Equal(0, pipeline.RenderPreview(page).RedrawnBubbles);

        // Nouvelle traduction : seule cette bulle est réécrite, sans nouvel effacement.
        page.Bubbles[0].TranslatedText = "UN TEXTE BIEN PLUS LONG QU'AVANT POUR CETTE BULLE";
        var steps = new List<RenderProgress>();
        var text = pipeline.RenderPreview(page, new SyncProgress(steps));
        Assert.Equal(1, text.RedrawnBubbles);
        Assert.Equal(2, eraser.Calls);
        Assert.Contains(steps, s => s.Step == "Écriture bulle 1");
        Assert.DoesNotContain(steps, s => s.Step.Contains("bulle 2"));
        AssertSameAsFullRender(page, text);

        // Contour et style : réécriture seulement.
        page.Bubbles[1].Outline = TextOutline.White;
        page.Bubbles[1].Style = FontVariant.Bold;
        Assert.Equal(1, pipeline.RenderPreview(page).RedrawnBubbles);
        Assert.Equal(2, eraser.Calls);

        // Position du texte dans le cadre : réécriture seulement.
        page.Bubbles[1].Vertical = TextVertical.Top;
        page.Bubbles[1].Horizontal = TextHorizontal.Left;
        var placed = pipeline.RenderPreview(page);
        Assert.Equal(1, placed.RedrawnBubbles);
        Assert.Equal(2, eraser.Calls);
        AssertSameAsFullRender(page, placed);

        // Cadre déplacé : cette bulle seule est effacée à nouveau, l'ancienne place retrouve l'image d'origine.
        page.Bubbles[1].Bounds = page.Bubbles[1].Bounds with { X = page.Bubbles[1].Bounds.X - 6, Y = page.Bubbles[1].Bounds.Y + 4 };
        var moved = pipeline.RenderPreview(page);
        Assert.Equal(1, moved.RedrawnBubbles);
        Assert.Equal(3, eraser.Calls);
        AssertSameAsFullRender(page, moved);

        // Bulle ignorée : sa zone redevient l'image d'origine.
        page.Bubbles[0].Skip = true;
        var skipped = pipeline.RenderPreview(page);
        Assert.Equal(0, skipped.RedrawnBubbles);
        Assert.Equal(1, skipped.TotalBubbles);
        AssertSameAsFullRender(page, skipped);

        // Et revient : l'effacement mémorisé est réutilisé.
        page.Bubbles[0].Skip = false;
        var back = pipeline.RenderPreview(page);
        Assert.Equal(1, back.RedrawnBubbles);
        Assert.Equal(3, eraser.Calls);
        AssertSameAsFullRender(page, back);

        // Cadre pivoté : effacé et écrit dans son repère, toujours identique à un rendu complet.
        page.Bubbles[1].Angle = 12;
        var rotated = pipeline.RenderPreview(page);
        Assert.Equal(1, rotated.RedrawnBubbles);
        AssertSameAsFullRender(page, rotated);
    }

    [Fact]
    public async Task Apercu_annule_en_cours_reste_coherent()
    {
        var (pipeline, _, page) = await NewPageAsync();
        using var __ = pipeline;
        pipeline.RenderPreview(page);

        page.Bubbles[0].TranslatedText = "PREMIÈRE RETOUCHE";
        page.Bubbles[1].Bounds = page.Bubbles[1].Bounds with { Width = page.Bubbles[1].Bounds.Width - 10 };
        page.Bubbles[1].TranslatedText = "DEUXIÈME RETOUCHE";
        using var cts = new CancellationTokenSource();
        var steps = 0;
        // Annulé après la première étape (effacement de la bulle 2), avant l'écriture des textes.
        var progress = new SyncProgress(null, _ => { if (++steps == 1) cts.Cancel(); });
        Assert.Throws<OperationCanceledException>(() => pipeline.RenderPreview(page, progress, cts.Token));

        var after = pipeline.RenderPreview(page);
        Assert.Equal(2, after.RedrawnBubbles);
        AssertSameAsFullRender(page, after);
    }

    private static async Task<(TranslationPipeline, CountingEraser, PageDocument)> NewPageAsync()
    {
        var dir = Directory.CreateTempSubdirectory("autotrad");
        var input = Path.Combine(dir.FullName, "page.png");
        using (var img = SyntheticPage.Create()) img.SaveImage(input);
        var eraser = new CountingEraser();
        var pipeline = new TranslationPipeline(new ContourBubbleDetector(), new FakeOcr(), new FakeTranslator(), eraser, new TextRenderer());
        var page = pipeline.Analyze(input);
        Assert.Equal(2, page.Bubbles.Count);
        await pipeline.TranslateAsync(page, new TranslationOptions());
        return (pipeline, eraser, page);
    }

    /// <summary>Compare l'aperçu à un rendu complet par un pipeline neuf (sans aucune mémoire).</summary>
    private static void AssertSameAsFullRender(PageDocument page, PreviewImage preview)
    {
        using var fresh = new TranslationPipeline(new ContourBubbleDetector(), new FakeOcr(), new FakeTranslator(), new OpenCvTextEraser(), new TextRenderer());
        using var expected = Cv2.ImDecode(fresh.RenderPng(page, onlyValidated: false), ImreadModes.Color);
        using var bgra = new Mat(preview.Height, preview.Width, MatType.CV_8UC4);
        System.Runtime.InteropServices.Marshal.Copy(preview.Pixels, 0, bgra.Data, preview.Pixels.Length);
        using var actual = bgra.CvtColor(ColorConversionCodes.BGRA2BGR);
        Assert.Equal(0, Cv2.Norm(expected, actual, NormTypes.L1));
    }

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

    private sealed class SyncProgress(List<RenderProgress>? list, Action<RenderProgress>? onReport = null) : IProgress<RenderProgress>
    {
        public void Report(RenderProgress value) { list?.Add(value); onReport?.Invoke(value); }
    }
}
