using AutoTrad.Core.Detection;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;
using OpenCvSharp;

namespace AutoTrad.Core.Tests;

/// <summary>Corrections manuelles des cadres, relecture et traduction en deux temps.</summary>
public class EditingTests
{
    private static readonly string PagePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "webtoon-page.png");

    [Fact]
    public void Reread_ReadsTheCorrectedFrame_AndResetsTranslation()
    {
        var ocr = new CountingOcr();
        using var pipeline = NewPipeline(ocr, new EchoTranslator());
        var page = pipeline.Analyze(PagePath);
        var bubble = page.Bubbles[0];
        bubble.TranslatedText = "ancienne traduction";
        bubble.Validated = true;

        // Cadre trop petit corrigé à la main : on l'agrandit.
        bubble.Bounds = new Box(380, 100, 262, 202);
        bubble.Edited = true;
        var before = ocr.Calls;
        pipeline.Reread(page, [bubble]);

        Assert.Equal(before + 1, ocr.Calls);
        Assert.False(bubble.Edited);
        Assert.Equal("", bubble.TranslatedText);
        Assert.False(bubble.Validated);
    }

    [Fact]
    public void Reread_OfAnEmptyArea_GivesNoText()
    {
        using var pipeline = NewPipeline(new CountingOcr(), new EchoTranslator());
        var page = pipeline.Analyze(PagePath);
        var drawn = new Bubble { Bounds = new Box(10, 1800, 120, 80), Edited = true };
        page.Bubbles.Add(drawn);
        pipeline.Reread(page, [drawn]);
        Assert.Equal("", drawn.SourceText);
        Assert.False(drawn.Edited);
    }

    [Fact]
    public void Reread_RemovesFramesOutsideTheImage_SoTranslationIsNeverBlocked()
    {
        using var pipeline = NewPipeline(new CountingOcr(), new EchoTranslator());
        var page = pipeline.Analyze(PagePath);
        var count = page.Bubbles.Count;
        var outside = new Bubble { Bounds = new Box(page.Width + 50, 100, 120, 80), Edited = true };
        var sliver = new Bubble { Bounds = new Box(page.Width - 4, 100, 120, 80), Edited = true };
        page.Bubbles.AddRange([outside, sliver]);

        pipeline.Reread(page, [outside, sliver]);

        Assert.Equal(count, page.Bubbles.Count);
        Assert.DoesNotContain(page.Bubbles, b => b.Edited);
        Assert.Equal(Enumerable.Range(1, count), page.Bubbles.Select(b => b.Index));
    }

    [Fact]
    public async Task Translate_OnlyMissing_KeepsManualCorrections()
    {
        var translator = new EchoTranslator();
        using var pipeline = NewPipeline(new CountingOcr(), translator);
        var page = pipeline.Analyze(PagePath);
        Assert.True(TranslationPipeline.NeedsTranslation(page));
        Assert.Equal(0, translator.Calls); // l'analyse seule ne traduit rien

        await pipeline.TranslateAsync(page, new TranslationOptions(), onlyMissing: true);
        Assert.Equal(1, translator.Calls);
        Assert.False(TranslationPipeline.NeedsTranslation(page));

        page.Bubbles[0].TranslatedText = "corrigé à la main";
        page.Bubbles[1].TranslatedText = "";
        await pipeline.TranslateAsync(page, new TranslationOptions(), onlyMissing: true);
        Assert.Equal("corrigé à la main", page.Bubbles[0].TranslatedText);
        Assert.StartsWith("FR:", page.Bubbles[1].TranslatedText);

        // Rien à faire : pas d'appel (pas de jetons dépensés).
        await pipeline.TranslateAsync(page, new TranslationOptions(), onlyMissing: true);
        Assert.Equal(2, translator.Calls);
    }

    [Fact]
    public void Renumber_FollowsReadingOrder_AndUnionMergesFrames()
    {
        var page = new PageDocument
        {
            Bubbles =
            [
                new Bubble { Bounds = new Box(10, 500, 50, 50) },
                new Bubble { Bounds = new Box(300, 20, 50, 50) },
                new Bubble { Bounds = new Box(10, 20, 50, 50) },
            ],
        };
        page.Renumber();
        Assert.Equal([new Box(10, 20, 50, 50), new Box(300, 20, 50, 50), new Box(10, 500, 50, 50)], page.Bubbles.Select(b => b.Bounds));
        Assert.Equal([1, 2, 3], page.Bubbles.Select(b => b.Index));
        Assert.Equal(new Box(10, 20, 340, 50), Box.Union(page.Bubbles[0].Bounds, page.Bubbles[1].Bounds));
    }

    private static TranslationPipeline NewPipeline(IOcrEngine ocr, ITranslator translator) =>
        new(new ContourBubbleDetector(), ocr, translator, new OpenCvTextEraser(), new TextRenderer());

    private sealed class CountingOcr : IOcrEngine
    {
        private int _calls;
        public int Calls => _calls;
        public string Recognize(Mat crop, Mat? textMask = null) => $"TEXT {Interlocked.Increment(ref _calls)}";
    }

    private sealed class EchoTranslator : ITranslator
    {
        public int Calls { get; private set; }
        public string Name => "echo";
        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, TranslationOptions o, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<string>>(texts.Select(t => "FR: " + t).ToList());
        }
    }
}
