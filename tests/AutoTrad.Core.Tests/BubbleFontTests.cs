using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Rendering;
using OpenCvSharp;

namespace AutoTrad.Core.Tests;

/// <summary>Police et taille choisies bulle par bulle.</summary>
public class BubbleFontTests
{
    private const string Text = "Je m'en vais tout de suite, attends-moi ici.";
    private static readonly Box Frame = new(50, 50, 400, 300);
    private static readonly string FontDir = Path.Combine(AppContext.BaseDirectory, "fonts");

    /// <summary>Police des Options introuvable : Comic Neue, choisie pour une bulle, s'en distingue.</summary>
    private static TextRenderer Renderer() => new(new TextStyle { FontFamily = "Police Absente", FallbackFamilies = [] }, [FontDir]);

    [Theory]
    [InlineData(6)]   // sous la taille minimale des Options
    [InlineData(18)]
    [InlineData(60)]  // au-dessus de la taille maximale des Options
    [InlineData(200)] // ne tient pas : respectée quand même
    public void La_taille_choisie_est_respectee(double size)
    {
        using var r = Renderer();
        var layout = r.Layout(Text, Frame, fontSize: size);
        Assert.Equal((float)size, layout.FontSize);
        // Rien n'est perdu ni coupé, même quand le texte déborde.
        Assert.Equal(Text.ToUpperInvariant(), string.Join(" ", layout.Lines.Select(l => l.Text)));
        // Le bloc reste au milieu du cadre.
        var middle = (layout.Lines[0].Baseline + layout.Lines[^1].Baseline - layout.FontSize * 0.7f) / 2;
        Assert.InRange(middle, 200 - size * 0.2 - 1, 200 + size * 0.2 + 1);
    }

    [Fact]
    public void Sans_choix_rien_ne_change()
    {
        using var r = Renderer();
        Assert.Same(r.Fonts, r.FontsFor(false, TextFont.Auto, null));
        Assert.Same(r.TitleFonts, r.FontsFor(true, TextFont.Auto, null));
        var bubble = new Bubble();
        Assert.Null(bubble.FontFamily);
        Assert.Null(bubble.FontSize);
        Assert.InRange(r.Layout(Text, Frame).FontSize, 10, 42);
    }

    [Fact]
    public void Police_choisie_sinon_police_habituelle_si_introuvable()
    {
        using var r = Renderer();
        var chosen = r.FontsFor(false, TextFont.Auto, "Comic Neue");
        Assert.Equal("Comic Neue", chosen.Get(FontVariant.Regular).Typeface.FamilyName);
        Assert.Contains("Bold", chosen.Get(FontVariant.Bold).Description);
        Assert.Same(chosen, r.FontsFor(true, TextFont.Title, "comic neue"));
        Assert.Same(r.Fonts, r.FontsFor(false, TextFont.Auto, "Police Supprimée"));
        // Un début de nom n'est pas un nom : « Comic » ne donne pas Comic Neue.
        Assert.Same(r.Fonts, r.FontsFor(false, TextFont.Auto, "Comic"));
        // Nom sans lettre latine : ne doit pas correspondre à toutes les polices.
        Assert.Same(r.Fonts, r.FontsFor(false, TextFont.Auto, "存在しない"));
    }

    [Fact]
    public void Liste_les_polices_du_dossier_en_premier_sans_doublon()
    {
        var families = FontLibrary.AvailableFamilies([FontDir, Path.Combine(FontDir, "absent")]);
        Assert.Equal("Comic Neue", families[0]);
        Assert.Equal(families.Count, families.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void L_apercu_suit_la_police_et_la_taille(double angle)
    {
        var path = Path.Combine(Path.GetTempPath(), $"autotrad-police-{Guid.NewGuid():N}.png");
        using (var img = new Mat(new Size(500, 400), MatType.CV_8UC3, new Scalar(90, 90, 90)))
        {
            img.Ellipse(new Point(250, 200), new Size(200, 150), 0, 0, 360, Scalar.White, -1);
            img.SaveImage(path);
        }
        try
        {
            using var pipeline = new TranslationPipeline(null!, null!, null!, new OpenCvTextEraser(), Renderer());
            var bubble = new Bubble { Bounds = Frame, TranslatedText = Text, Angle = angle };
            var page = new PageDocument { ImagePath = path, Width = 500, Height = 400, Bubbles = { bubble } };
            var auto = pipeline.RenderPreview(page).Pixels;
            Assert.InRange(bubble.RenderedFontSize, 10, 42);

            bubble.FontSize = 14;
            var small = pipeline.RenderPreview(page);
            Assert.Equal(1, small.RedrawnBubbles);
            Assert.Equal(14, bubble.RenderedFontSize);
            Assert.NotEqual(auto, small.Pixels);

            bubble.FontFamily = "Comic Neue";
            Assert.NotEqual(small.Pixels, pipeline.RenderPreview(page).Pixels);

            bubble.FontSize = null; bubble.FontFamily = null;
            Assert.Equal(auto, pipeline.RenderPreview(page).Pixels);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Enregistrees_avec_le_projet()
    {
        var path = Path.Combine(Path.GetTempPath(), $"autotrad-police-{Guid.NewGuid():N}.json");
        PageDocument.SaveProject(path, [new PageDocument { Bubbles = { new Bubble { FontFamily = "Comic Neue", FontSize = 17.5 }, new Bubble() } }]);
        var b = PageDocument.LoadProject(path)[0].Bubbles;
        File.Delete(path);
        Assert.Equal(("Comic Neue", 17.5), (b[0].FontFamily, b[0].FontSize));
        Assert.Equal((null, null), (b[1].FontFamily, b[1].FontSize));
    }
}
