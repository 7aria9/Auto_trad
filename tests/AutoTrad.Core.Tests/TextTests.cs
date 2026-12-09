using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;

namespace AutoTrad.Core.Tests;

public class TextTests
{
    [Fact]
    public void Normalize_JoinsLinesAndHyphenatedWords()
    {
        Assert.Equal("WHERE ARE YOU GOING, IDIOT?", TextCleanup.Normalize("WHERE ARE YOU GO-\nING ,\nIDIOT ?\n"));
    }

    [Fact]
    public void SentenceCase_ConvertsAllCaps()
    {
        Assert.Equal("Hey! I said wait.", DeepLTranslator.SentenceCase("HEY! I SAID WAIT."));
        Assert.Equal("Already Mixed", DeepLTranslator.SentenceCase("Already Mixed"));
    }

    [Fact]
    public void ParseTranslations_ToleratesCodeFences()
    {
        var parsed = LlmPrompt.ParseTranslations("```json\n{\"translations\": [\"Salut\", \"Où vas-tu ?\"]}\n```", 2);
        Assert.Equal(["Salut", "Où vas-tu ?"], parsed);
        Assert.Throws<FormatException>(() => LlmPrompt.ParseTranslations("{\"translations\": [\"a\"]}", 2));
    }

    [Fact]
    public void FrenchPunctuation_StaysOnSameLine()
    {
        Assert.Equal("Où vas-tu\u00A0? «\u00A0Hyung\u00A0»", TextRenderer.KeepFrenchPunctuation("Où vas-tu ? « Hyung »"));
    }

    [Fact]
    public void Fit_ShrinksFontForLongText()
    {
        using var r = new TextRenderer();
        var bubble = new AutoTrad.Core.Models.Box(0, 0, 260, 140);
        var shortText = r.Layout("SALUT !", bubble);
        var longText = r.Layout("JE T'AI DÉJÀ DIT QUE JE NE VOULAIS PLUS JAMAIS TE REVOIR DANS CE QUARTIER, TU M'ENTENDS ?", bubble);
        Assert.True(longText.FontSize < shortText.FontSize);
        Assert.False(longText.Overflows);
        Assert.True(longText.Lines.Count > 1);
        // Ovale : les lignes du haut et du bas sont plus courtes que celle du milieu.
        var widths = longText.Lines.Select(l => l.Width).ToList();
        Assert.True(widths[0] < widths.Max() && widths[^1] < widths.Max());
    }
}

public class OutlineTests
{
    /// <summary>Pixels blancs autour du texte noir, sur un fond gris (le contour blanc s'y voit).</summary>
    private static int WhitePixels(TextOutline outline, float optionsStroke)
    {
        using var renderer = new TextRenderer(new TextStyle { StrokeWidth = optionsStroke },
            [Path.Combine(AppContext.BaseDirectory, "fonts")]);
        using var bitmap = new SkiaSharp.SKBitmap(300, 200);
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        {
            canvas.Clear(new SkiaSharp.SKColor(128, 128, 128));
            renderer.Draw(canvas, new AutoTrad.Core.Models.Box(0, 0, 300, 200), "BONJOUR À TOUS", outline: outline);
        }
        var count = 0;
        for (var y = 0; y < bitmap.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
            if (bitmap.GetPixel(x, y).Red > 240) count++;
        return count;
    }

    [Fact]
    public void Outline_PerBubbleChoiceOverridesOptions()
    {
        Assert.Equal(0, WhitePixels(TextOutline.Auto, 0));   // défaut des Options : pas de contour
        Assert.True(WhitePixels(TextOutline.White, 0) > 200); // forcé sur la bulle
        Assert.True(WhitePixels(TextOutline.Auto, 4) > 200);  // contour des Options
        Assert.Equal(0, WhitePixels(TextOutline.None, 4));    // retiré sur la bulle
    }
}
