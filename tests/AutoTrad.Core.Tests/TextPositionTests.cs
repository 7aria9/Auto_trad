using AutoTrad.Core.Analysis;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Rendering;
using OpenCvSharp;

namespace AutoTrad.Core.Tests;

/// <summary>Position du texte traduit dans le cadre : au milieu par défaut, ou haut/bas et gauche/droite.</summary>
public class TextPositionTests
{
    private const string Text = "Je m'en vais.";
    private static readonly Box Bubble = new(100, 100, 400, 300);

    private static TextRenderer Renderer() => new(
        new TextStyle { FontFamily = "Comic Neue", FallbackFamilies = [], MaxFontSize = 24 },
        [Path.Combine(AppContext.BaseDirectory, "fonts")]);

    /// <summary>Grande bulle ovale vide sur fond sombre.</summary>
    private static Mat Page()
    {
        var img = new Mat(new Size(600, 500), MatType.CV_8UC3, new Scalar(90, 90, 90));
        img.Ellipse(new Point(300, 250), new Size(200, 150), 0, 0, 360, Scalar.White, -1);
        img.Ellipse(new Point(300, 250), new Size(200, 150), 0, 0, 360, Scalar.Black, 3);
        return img;
    }

    /// <summary>Rectangle des pixels réellement écrits.</summary>
    private static Rect Ink(Box frame, TextVertical v = TextVertical.Middle, TextHorizontal h = TextHorizontal.Center,
        string text = Text, double angle = 0)
    {
        var path = Path.Combine(Path.GetTempPath(), $"autotrad-pos-{Guid.NewGuid():N}.png");
        using var page = Page();
        page.SaveImage(path);
        try
        {
            using var renderer = Renderer();
            using var pipeline = new TranslationPipeline(null!, null!, null!, new OpenCvTextEraser(), renderer);
            var doc = new PageDocument { ImagePath = path, Width = 600, Height = 500 };
            doc.Bubbles.Add(new Bubble { Bounds = frame, TranslatedText = text, Vertical = v, Horizontal = h, Angle = angle });
            using var result = Cv2.ImDecode(pipeline.RenderPng(doc, onlyValidated: false), ImreadModes.Color);
            using var diff = new Mat();
            Cv2.Absdiff(page, result, diff);
            using var gray = diff.CvtColor(ColorConversionCodes.BGR2GRAY);
            using var ink = gray.Threshold(60, 255, ThresholdTypes.Binary);
            return Cv2.BoundingRect(ink);
        }
        finally { File.Delete(path); }
    }

    private static double Cx(Rect r) => r.X + r.Width / 2.0;
    private static double Cy(Rect r) => r.Y + r.Height / 2.0;

    [Theory]
    [InlineData(100, 100, 400, 300)] // cadre = bulle
    [InlineData(170, 150, 200, 100)] // petit cadre décalé en haut à gauche de la bulle
    [InlineData(260, 260, 180, 90)]  // petit cadre décalé en bas à droite
    public void Par_defaut_le_texte_est_au_milieu_du_cadre(int x, int y, int w, int h)
    {
        var ink = Ink(new Box(x, y, w, h));
        Assert.InRange(Cx(ink), x + w / 2.0 - 3, x + w / 2.0 + 3);
        Assert.InRange(Cy(ink), y + h / 2.0 - 4, y + h / 2.0 + 4);
    }

    [Fact]
    public void Haut_bas_gauche_droite_deplacent_le_texte_sans_sortir_de_la_bulle()
    {
        var middle = Ink(Bubble);
        var top = Ink(Bubble, TextVertical.Top);
        var bottom = Ink(Bubble, TextVertical.Bottom);
        var left = Ink(Bubble, h: TextHorizontal.Left);
        var right = Ink(Bubble, h: TextHorizontal.Right);
        Assert.True(top.Bottom < middle.Top, $"haut {top}, milieu {middle}");
        Assert.True(bottom.Top > middle.Bottom, $"bas {bottom}, milieu {middle}");
        Assert.True(left.X < middle.X - 40, $"gauche {left}, milieu {middle}");
        Assert.True(right.Right > middle.Right + 40, $"droite {right}, milieu {middle}");
        Assert.InRange(Cx(top), 297, 303);
        Assert.InRange(Cy(left), 246, 254);

        foreach (var v in Enum.GetValues<TextVertical>())
        foreach (var h in Enum.GetValues<TextHorizontal>())
        {
            var r = Ink(Bubble, v, h);
            foreach (var (px, py) in new[] { (r.Left, r.Top), (r.Right, r.Top), (r.Left, r.Bottom), (r.Right, r.Bottom) })
                Assert.True(Math.Pow((px - 300) / 200.0, 2) + Math.Pow((py - 250) / 150.0, 2) < 1, $"{v}/{h} sort de la bulle : {r}");
        }
    }

    [Fact]
    public void Texte_cale_a_gauche_ou_a_droite_dans_un_cadre_sans_bulle()
    {
        using var image = new Mat(new Size(600, 500), MatType.CV_8UC3, new Scalar(90, 90, 90));
        using var shape = BubbleShape.AnalyzeFree(image, Bubble, null);
        using var r = Renderer();
        const string text = "Un texte assez long pour tenir sur plusieurs lignes dans ce cadre";
        var left = r.Layout(text, Bubble, shape, horizontal: TextHorizontal.Left);
        var right = r.Layout(text, Bubble, shape, horizontal: TextHorizontal.Right);
        Assert.True(left.Lines.Count > 1);
        Assert.All(left.Lines, l => Assert.Equal(left.Lines[0].X, l.X, 1f));
        Assert.All(right.Lines, l => Assert.Equal(right.Lines[0].X + right.Lines[0].Width, l.X + l.Width, 1f));
    }

    [Fact]
    public void Cadre_mal_place_dans_la_bulle_ne_rapetisse_pas_le_texte()
    {
        using var image = Page();
        using var r = Renderer();
        const string text = "Je t'ai déjà dit que je ne voulais plus jamais te revoir dans ce quartier, tu m'entends ? Va-t'en maintenant !";
        // Cadre qui descend bien plus bas que la bulle.
        var tall = new Box(100, 100, 400, 390);
        using var shape = BubbleShape.Analyze(image, tall);
        using var exact = BubbleShape.Analyze(image, Bubble);
        Assert.True(r.Layout(text, tall, shape).FontSize >= 0.85f * r.Layout(text, Bubble, exact).FontSize);
    }

    [Fact]
    public void Cadre_pivote_garde_le_texte_au_milieu()
    {
        var ink = Ink(new Box(200, 200, 200, 100), angle: 30);
        Assert.InRange(Cx(ink), 296, 304);
        Assert.InRange(Cy(ink), 245, 255);
    }

    [Fact]
    public void Position_enregistree_avec_le_projet()
    {
        var path = Path.Combine(Path.GetTempPath(), $"autotrad-pos-{Guid.NewGuid():N}.json");
        var page = new PageDocument();
        page.Bubbles.Add(new Bubble { Vertical = TextVertical.Bottom, Horizontal = TextHorizontal.Left });
        PageDocument.SaveProject(path, [page]);
        var b = PageDocument.LoadProject(path)[0].Bubbles[0];
        File.Delete(path);
        Assert.Equal((TextVertical.Bottom, TextHorizontal.Left), (b.Vertical, b.Horizontal));
        // Projet enregistré avant ces réglages : au milieu.
        Assert.Equal((TextVertical.Middle, TextHorizontal.Center), (new Bubble().Vertical, new Bubble().Horizontal));
    }
}
