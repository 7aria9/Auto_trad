using AutoTrad.Core.Analysis;
using AutoTrad.Core.Models;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Rendering;
using OpenCvSharp;

namespace AutoTrad.Core.Tests;

/// <summary>Texte libre : choix entre la police des bulles et celle des titres.</summary>
// Même image de test sur le disque que les autres tests de texte libre : pas en parallèle.
[Collection("FreeTextPage")]
public class FreeTextFontTests
{
    private static readonly string FontDir = Path.Combine(AppContext.BaseDirectory, "fonts");

    /// <summary>Police des bulles = Comic Neue, police des titres = introuvable (police par défaut) : deux polices bien distinctes.</summary>
    private static TextRenderer Renderer(TextFont freeTextDefault = TextFont.Title) =>
        new(new TextStyle
        {
            FontFamily = "Comic Neue", FallbackFamilies = [],
            TitleFontFamily = "Police Titre Absente", TitleFallbackFamilies = [],
            FreeTextFont = freeTextDefault,
        }, [FontDir]);

    [Fact]
    public void Choisit_la_police_selon_la_bulle_et_les_options()
    {
        using var r = Renderer();
        Assert.Same(r.Fonts, r.FontsFor(freeText: false));
        Assert.Same(r.TitleFonts, r.FontsFor(freeText: true));
        Assert.Same(r.Fonts, r.FontsFor(freeText: true, TextFont.Bubble));
        Assert.Same(r.TitleFonts, r.FontsFor(freeText: false, TextFont.Title));

        using var bubbleDefault = Renderer(TextFont.Bubble);
        Assert.Same(bubbleDefault.Fonts, bubbleDefault.FontsFor(freeText: true));
        Assert.Same(bubbleDefault.TitleFonts, bubbleDefault.FontsFor(freeText: true, TextFont.Title));
    }

    [Fact]
    public void Texte_libre_ecrit_avec_la_police_choisie()
    {
        using var image = Cv2.ImRead(FreeTextTests.MakePage());
        using var shape = BubbleShape.AnalyzeFree(image, FreeTextTests.Title, null);
        Assert.True(shape.IsFreeText);
        using var r = Renderer();
        const string text = "La Voie Céleste";

        var auto = r.Layout(text, FreeTextTests.Title, shape, sourceText: "Heaven's Path");
        var title = r.Layout(text, FreeTextTests.Title, shape, sourceText: "Heaven's Path", font: TextFont.Title);
        var bubble = r.Layout(text, FreeTextTests.Title, shape, sourceText: "Heaven's Path", font: TextFont.Bubble);

        Assert.Equal(Widths(auto), Widths(title));
        Assert.NotEqual(Widths(title), Widths(bubble));
        Assert.Contains("Comic Neue", r.FontsFor(true, TextFont.Bubble).Get(FontVariant.Regular).Description);
        Assert.DoesNotContain("Comic Neue", r.FontsFor(true, TextFont.Title).Get(FontVariant.Regular).Description);
    }

    private static string Widths(TextLayout l) =>
        l.FontSize.ToString("0.0") + ":" + string.Join(",", l.Lines.Select(x => x.Width.ToString("0.0")));

    [Fact]
    public void Police_enregistree_avec_le_projet_et_les_reglages()
    {
        var path = Path.Combine(Path.GetTempPath(), $"autotrad-font-{Guid.NewGuid():N}.json");
        var page = new PageDocument();
        page.Bubbles.Add(new Bubble { Kind = BubbleKind.FreeText, Font = TextFont.Bubble });
        PageDocument.SaveProject(path, [page]);
        var loaded = PageDocument.LoadProject(path);
        Assert.Equal(TextFont.Bubble, loaded[0].Bubbles[0].Font);
        File.Delete(path);

        var settings = new AppSettings();
        Assert.Equal(TextFont.Title, settings.TextStyle.FreeTextFont);
        settings.TextStyle.FreeTextFont = TextFont.Bubble;
        Assert.Equal(TextFont.Bubble, settings.Clone().TextStyle.FreeTextFont);
    }
}
