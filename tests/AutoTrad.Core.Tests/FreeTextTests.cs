using AutoTrad.Core.Analysis;
using AutoTrad.Core.Detection;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;
using OpenCvSharp;
using SkiaSharp;

namespace AutoTrad.Core.Tests;

/// <summary>Titre en couleur sur le dessin (hors bulle) : lecture, mesure de l'effet, rendu.</summary>
// Même image de test sur le disque que les autres tests de texte libre : pas en parallèle.
[Collection("FreeTextPage")]
public class FreeTextTests
{
    private static readonly string FontDir = Path.Combine(AppContext.BaseDirectory, "fonts");
    private static readonly SKColor Orange = new(244, 117, 24), Yellow = new(246, 200, 80), Brown = new(110, 50, 10);
    internal static readonly Box Title = new(60, 180, 680, 300);

    /// <summary>Page de test : fond en dégradé avec lignes de vitesse, titre orange→jaune à contour brun.</summary>
    internal static string MakePage(bool withTitle = true)
    {
        var path = Path.Combine(Path.GetTempPath(), withTitle ? "autotrad-free-text.png" : "autotrad-free-text-fond.png");
        using var bmp = new SKBitmap(800, 700);
        using (var c = new SKCanvas(bmp))
        {
            using var bg = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, 700),
                [new SKColor(250, 225, 190), new SKColor(250, 240, 215)], SKShaderTileMode.Clamp) };
            c.DrawRect(0, 0, 800, 700, bg);
            using var line = new SKPaint { Color = new SKColor(120, 70, 40, 160), StrokeWidth = 2, IsAntialias = true };
            var rnd = new Random(3);
            for (var i = 0; i < 40; i++) { var x = rnd.Next(0, 800); c.DrawLine(x, 0, 400 + (x - 400) * 0.2f, 700, line); }

            if (withTitle)
            {
                using var tf = SKTypeface.FromFile(Path.Combine(FontDir, "ComicNeue-Bold.otf"));
                using var stroke = new SKPaint { Typeface = tf, TextSize = 110, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 12, Color = Brown, StrokeJoin = SKStrokeJoin.Round };
                using var fill = new SKPaint { Typeface = tf, TextSize = 110, IsAntialias = true,
                    Shader = SKShader.CreateLinearGradient(new SKPoint(0, 230), new SKPoint(0, 440), [Orange, Yellow], SKShaderTileMode.Clamp) };
                foreach (var (t, y) in new[] { ("HEAVEN'S", 310f), ("PATH", 440f) })
                {
                    var x = 400 - fill.MeasureText(t) / 2;
                    c.DrawText(t, x, y, stroke);
                    c.DrawText(t, x, y, fill);
                }
            }
        }
        using (var f = File.Create(path)) bmp.Encode(f, SKEncodedImageFormat.Png, 100);
        return path;
    }

    private sealed class FixedOcr(string text) : IOcrEngine
    {
        public string Recognize(Mat crop, Mat? textMask = null) => text;
    }

    private static TranslationPipeline Pipeline(IOcrEngine ocr) =>
        new(new ContourBubbleDetector(), ocr, new ManualTranslator(), new OpenCvTextEraser(),
            new TextRenderer(new TextStyle { FontFamily = "Comic Neue", FallbackFamilies = [], TitleFontFamily = "Comic Neue", TitleFallbackFamilies = [] }, [FontDir]));

    [Fact]
    public void Isole_les_lettres_et_mesure_degrade_contour()
    {
        using var image = Cv2.ImRead(MakePage());
        using var roi = new Mat(image, new Rect(Title.X, Title.Y, Title.Width, Title.Height));
        var (channel, mask) = FreeText.BestMask(roi);
        using (mask)
        {
            Cv2.ImWrite(Path.Combine(Path.GetTempPath(), "autotrad-free-mask.png"), mask);
            var height = FreeText.LetterHeight(mask, out var letters);
            Assert.InRange(letters, 8, 16);          // HEAVEN'S + PATH
            Assert.InRange(height, 60, 100);

            var e = FreeText.MeasureEffect(roi, mask);
            Assert.True(e.TopColor.Val2 > 200 && e.TopColor.Val1 < 170, $"haut {e.TopColor} ({channel})");   // orange
            Assert.True(e.BottomColor.Val1 > e.TopColor.Val1 + 25, $"bas {e.BottomColor}");                   // plus jaune
            Assert.InRange(e.OutlineWidth, 3, 9);
            Assert.True(e.OutlineColor.Val2 < 170 && e.OutlineColor.Val0 < 90, $"contour {e.OutlineColor}");  // brun foncé
        }
    }

    [Fact]
    public void Un_cadre_dessine_sur_un_titre_devient_un_texte_libre_et_garde_son_effet()
    {
        var path = MakePage();
        using var pipeline = Pipeline(new FixedOcr("Heaven's Path"));
        var page = new PageDocument { ImagePath = path, Width = 800, Height = 700 };
        var drawn = new Bubble { Bounds = Title, Kind = BubbleKind.Auto, Edited = true };
        page.Bubbles.Add(drawn);

        pipeline.Reread(page, [drawn]);
        Assert.Equal(BubbleKind.FreeText, drawn.Kind);
        Assert.NotNull(drawn.TextChannel);
        Assert.Equal("Heaven's Path", drawn.SourceText);

        drawn.TranslatedText = "Voie Céleste";
        drawn.Validated = true;
        using var output = Cv2.ImDecode(pipeline.RenderPng(page), ImreadModes.Color);
        using var roi = new Mat(output, new Rect(Title.X, Title.Y, Title.Width, Title.Height));

        // La traduction reprend le dégradé et le contour : on retrouve de l'orange vif et du brun foncé.
        int orange = 0, brown = 0;
        for (var y = 0; y < roi.Rows; y += 2)
        for (var x = 0; x < roi.Cols; x += 2)
        {
            var p = roi.At<Vec3b>(y, x);
            if (p.Item2 > 220 && p.Item1 is > 100 and < 170 && p.Item0 < 80) orange++;
            if (p.Item2 < 150 && p.Item1 < 90 && p.Item0 < 50) brown++;
        }
        Assert.True(orange > 200, $"orange {orange}");
        Assert.True(brown > 200, $"contour {brown}");
    }

    [Fact]
    public void Un_cadre_sur_une_bulle_blanche_reste_une_bulle()
    {
        using var bmp = new SKBitmap(400, 300);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(new SKColor(90, 110, 140));
            using var fill = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var border = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 3, IsAntialias = true };
            c.DrawOval(200, 150, 170, 110, fill); c.DrawOval(200, 150, 170, 110, border);
            using var p = new SKPaint { Color = SKColors.Black, TextSize = 26, IsAntialias = true };
            c.DrawText("WHAT ARE YOU DOING?", 75, 160, p);
        }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        using var image = Cv2.ImDecode(data.ToArray(), ImreadModes.Color);
        Assert.True(FreeText.LooksLikeBubble(image, new Box(25, 35, 350, 230)));
    }

    [Fact]
    public void Lit_les_cadres_rendus_par_Claude()
    {
        var boxes = ClaudeFreeTextFinder.Parse(
            "Voici : [{\"text\": \"Heaven's Path\", \"box\": [100, 550, 900, 700]}, {\"text\": \"x\", \"box\": [1, 2]}]", 1200, 3333);
        var b = Assert.Single(boxes);
        // 100-900 × 550-700 sur 1200 × 3333, agrandi de 7,5 % de chaque côté.
        Assert.Equal(48, b.X);
        Assert.Equal(1152, b.Right);
        Assert.InRange(b.Y, 1790, 1800);
        Assert.InRange(b.Bottom, 2365, 2375);
        Assert.Empty(ClaudeFreeTextFinder.Parse("pas de JSON", 100, 100));
    }

    [Fact]
    public void Tesseract_lit_le_titre_en_couleur_si_disponible()
    {
        var tessdata = new[] { "/usr/share/tesseract-ocr/5/tessdata", Path.Combine(AppContext.BaseDirectory, "models", "tessdata") }
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "eng.traineddata")));
        if (tessdata is null) return; // données d'OCR absentes (CI) : rien à vérifier ici
        TesseractOcrEngine engine;
        try { engine = new TesseractOcrEngine(tessdata); }
        catch (Exception) { return; } // bibliothèque native absente sur cette machine
        using var pipeline = Pipeline(engine);
        var page = new PageDocument { ImagePath = MakePage(), Width = 800, Height = 700 };
        var drawn = new Bubble { Bounds = Title, Kind = BubbleKind.FreeText, Edited = true };
        page.Bubbles.Add(drawn);
        pipeline.Reread(page, [drawn]);
        Assert.Contains("HEAVEN", drawn.SourceText.ToUpperInvariant());
        Assert.Contains("PATH", drawn.SourceText.ToUpperInvariant());
    }
}
