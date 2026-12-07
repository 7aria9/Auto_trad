using AutoTrad.Core.Analysis;
using AutoTrad.Core.Models;
using AutoTrad.Core.Rendering;
using OpenCvSharp;
using SkiaSharp;

namespace AutoTrad.Core.Tests;

public class FontStyleTests
{
    private static readonly string FontDir = Path.Combine(AppContext.BaseDirectory, "fonts");
    private static string Font(string name) => Path.Combine(FontDir, $"ComicNeue-{name}.otf");

    /// <summary>Bulle ovale avec deux lignes de texte écrites dans la police donnée.</summary>
    private static Mat DrawBubble(string fontFile, float size)
    {
        using var bmp = new SKBitmap(500, 260);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.Gray);
            using var fill = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var stroke = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3 };
            c.DrawOval(250, 130, 240, 120, fill);
            c.DrawOval(250, 130, 240, 120, stroke);
            using var tf = SKTypeface.FromFile(fontFile);
            using var p = new SKPaint { Typeface = tf, TextSize = size, IsAntialias = true, Color = SKColors.Black };
            foreach (var (t, y) in new[] { ("WHAT ARE YOU DOING", 125f), ("HERE, HYUNG?", 125f + size * 1.2f) })
                c.DrawText(t, 250 - p.MeasureText(t) / 2, y, p);
        }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return Cv2.ImDecode(data.ToArray(), ImreadModes.Color);
    }

    private static Bubble Measured(string variant, float size)
    {
        using var img = DrawBubble(Font(variant), size);
        using var shape = BubbleShape.Analyze(img, new Box(5, 5, 490, 250));
        var m = TextStyleDetector.Measure(shape.TextMask, shape.LetterHeight);
        Assert.NotNull(m);
        return new Bubble { TextWeight = m!.Value.Weight, TextSlant = m.Value.Slant };
    }

    [Fact]
    public void Detecte_gras_et_italique_par_rapport_au_reste_de_la_page()
    {
        var page = new[]
        {
            Measured("Regular", 20), Measured("Regular", 28), Measured("Regular", 40),
            Measured("Bold", 24), Measured("Italic", 28), Measured("BoldItalic", 28),
        };
        TextStyleDetector.Classify(page);

        Assert.Equal(
            new[] { FontVariant.Regular, FontVariant.Regular, FontVariant.Regular, FontVariant.Bold, FontVariant.Italic, FontVariant.BoldItalic },
            page.Select(b => b.DetectedStyle));
    }

    [Theory]
    [InlineData("Regular", FontVariant.Regular)]
    [InlineData("Bold", FontVariant.Bold)]
    [InlineData("Italic", FontVariant.Italic)]
    public void Detecte_le_style_d_une_bulle_seule(string variant, FontVariant expected)
    {
        var bubble = Measured(variant, 28);
        TextStyleDetector.Classify([bubble]);
        Assert.Equal(expected, bubble.DetectedStyle);
    }

    [Fact]
    public void Choix_manuel_prioritaire_sur_le_style_detecte()
    {
        var b = new Bubble { DetectedStyle = FontVariant.Bold };
        Assert.Equal(FontVariant.Bold, b.EffectiveStyle);
        b.Style = FontVariant.Italic;
        Assert.Equal(FontVariant.Italic, b.EffectiveStyle);
        Assert.Equal(FontVariant.Regular, new Bubble().EffectiveStyle);
    }

    [Fact]
    public void Prend_chaque_variante_dans_la_famille()
    {
        var style = new TextStyle { FontFamily = "Comic Neue", FallbackFamilies = [] };
        using var fonts = new FontLibrary(style, [FontDir]);

        Assert.True(fonts.HasPrimaryFamily);
        foreach (var v in new[] { FontVariant.Regular, FontVariant.Bold, FontVariant.Italic, FontVariant.BoldItalic })
        {
            var face = fonts.Get(v);
            Assert.False(face.FakeBold, v.ToString());
            Assert.Equal(0, face.SkewX);
            Assert.StartsWith("Comic Neue", face.Typeface.FamilyName);
            Assert.Equal(v.IsBold(), face.Typeface.FontWeight >= 600);
            Assert.Equal(v.IsItalic(), face.Typeface.FontSlant != SKFontStyleSlant.Upright);
        }
    }

    [Fact]
    public void Simule_les_variantes_absentes_et_utilise_les_familles_de_secours()
    {
        var dir = Directory.CreateTempSubdirectory("autotrad-fonts").FullName;
        try
        {
            File.Copy(Font("Regular"), Path.Combine(dir, "ComicNeue-Regular.otf"));
            // Komika absente : on tombe sur la famille de secours, seulement en normal ici.
            var style = new TextStyle { FontFamily = "Komika Text", FallbackFamilies = ["Komika Hand", "Comic Neue"] };
            using var fonts = new FontLibrary(style, [dir]);

            var bold = fonts.Get(FontVariant.Bold);
            var italic = fonts.Get(FontVariant.Italic);
            // Sur une machine où Komika est installée, elle est prise : le test ne vaut que sans elle.
            if (fonts.HasPrimaryFamily) return;
            Assert.StartsWith("Comic Neue", bold.Typeface.FamilyName);
            if (bold.Typeface.FontWeight < 600) Assert.True(bold.FakeBold);
            if (italic.Typeface.FontSlant == SKFontStyleSlant.Upright) Assert.True(italic.SkewX < 0);
            Assert.Contains("Normal", fonts.Describe());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Le_style_est_enregistre_dans_le_projet()
    {
        var path = Path.GetTempFileName();
        try
        {
            var page = new PageDocument { Bubbles = [new Bubble { DetectedStyle = FontVariant.Bold, Style = FontVariant.Italic, TextWeight = 0.2 }] };
            PageDocument.SaveProject(path, [page]);
            Assert.Contains("\"Italic\"", File.ReadAllText(path));
            var loaded = PageDocument.LoadProject(path)[0].Bubbles[0];
            Assert.Equal(FontVariant.Bold, loaded.DetectedStyle);
            Assert.Equal(FontVariant.Italic, loaded.Style);
        }
        finally { File.Delete(path); }
    }
}
