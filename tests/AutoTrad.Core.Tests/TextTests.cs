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
