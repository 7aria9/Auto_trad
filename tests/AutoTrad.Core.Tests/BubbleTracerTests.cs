using AutoTrad.Core.Analysis;
using AutoTrad.Core.Detection;
using AutoTrad.Core.Models;
using OpenCvSharp;
using Xunit.Abstractions;

namespace AutoTrad.Core.Tests;

/// <summary>Contour réel des bulles et accrochage d'un rectangle tracé à la main.</summary>
public class BubbleTracerTests(ITestOutputHelper output)
{
    private static readonly Scalar Drawing = new(150, 120, 90);

    private static Mat Page(bool dividers, params (Point Center, Size Axes, string[] Lines)[] bubbles)
    {
        var img = new Mat(1100, 1000, MatType.CV_8UC3, Drawing);
        if (!dividers) foreach (var b in bubbles) img.Ellipse(b.Center, b.Axes, 0, 0, 360, Scalar.All(0), 6, LineTypes.AntiAlias);
        foreach (var b in bubbles) img.Ellipse(b.Center, b.Axes, 0, 0, 360, Scalar.All(255), -1, LineTypes.AntiAlias);
        if (dividers) foreach (var b in bubbles) img.Ellipse(b.Center, b.Axes, 0, 0, 360, Scalar.All(0), 4, LineTypes.AntiAlias);
        foreach (var b in bubbles)
            for (var i = 0; i < b.Lines.Length; i++)
            {
                if (b.Lines[i].Length == 0) continue; // ligne vide entre deux blocs
                var w = Cv2.GetTextSize(b.Lines[i], HersheyFonts.HersheySimplex, 0.7, 2, out _).Width;
                img.PutText(b.Lines[i], new Point(b.Center.X - w / 2, b.Center.Y + 6 + (int)((i - (b.Lines.Length - 1) / 2.0) * 27)),
                    HersheyFonts.HersheySimplex, 0.7, Scalar.All(0), 2, LineTypes.AntiAlias);
            }
        return img;
    }

    private static readonly string[] Lines1 = ["THAT IS RIGHT, PLEASE", "CONSIDER OUR FEELINGS", "WE ARE DIFFERENT"];
    private static readonly string[] Lines2 = ["ONCE THIS IS OVER", "WE STILL NEED TO", "RESUME TRAINING"];

    private static Mat Simple() => Page(false, (new Point(400, 400), new Size(220, 120), Lines1));
    private static readonly Box SimpleBox = new(180, 280, 440, 240);

    // Double bulle soudée en diagonale.
    private static Mat Fused() => Page(false, (new Point(390, 360), new Size(240, 110), Lines1), (new Point(540, 510), new Size(220, 105), Lines2));
    private static readonly Box First = new(150, 250, 480, 220), Second = new(320, 405, 440, 210);

    private void AssertBoxes(IReadOnlyList<Box> actual, params Box[] expected)
    {
        output.WriteLine(string.Join(" + ", actual));
        Assert.Equal(expected.Length, actual.Count);
        for (var i = 0; i < expected.Length; i++) Assert.True(actual[i].IoU(expected[i]) > 0.85, $"{actual[i]} / {expected[i]}");
    }

    [Theory]
    [InlineData(150, 250, 500, 300)] // large autour de la bulle
    [InlineData(100, 200, 600, 420)] // très large
    [InlineData(230, 330, 340, 140)] // autour du texte seulement
    [InlineData(200, 300, 330, 240)] // décalé, coupe un côté de la bulle
    public void Trace_grossier_accroche_la_bulle(int x, int y, int w, int h)
    {
        using var img = Simple();
        AssertBoxes(BubbleTracer.Snap(img, new Box(x, y, w, h)), SimpleBox);
    }

    [Fact]
    public void Contour_suit_l_ovale_et_non_le_rectangle()
    {
        using var img = Simple();
        var points = BubbleTracer.Trace(img, SimpleBox, 0, BubbleKind.Bubble);
        Assert.NotNull(points);
        Assert.All(points!, p =>
        {
            double dx = (p.X - 220) / 220, dy = (p.Y - 120) / 120;
            Assert.InRange(Math.Sqrt(dx * dx + dy * dy), 0.93, 1.05);
        });
    }

    [Fact]
    public void Contour_d_un_cadre_pivote_reste_sur_la_bulle()
    {
        using var img = new Mat(900, 900, MatType.CV_8UC3, Drawing);
        img.Ellipse(new Point(450, 450), new Size(220, 110), 20, 0, 360, Scalar.All(0), 6, LineTypes.AntiAlias);
        img.Ellipse(new Point(450, 450), new Size(220, 110), 20, 0, 360, Scalar.All(255), -1, LineTypes.AntiAlias);
        img.PutText("HELLO THERE", new Point(370, 455), HersheyFonts.HersheySimplex, 0.8, Scalar.All(0), 2, LineTypes.AntiAlias);
        var points = BubbleTracer.Trace(img, new Box(230, 340, 440, 220), 20, BubbleKind.Bubble);
        Assert.NotNull(points);
        Assert.All(points!, p => Assert.InRange(Math.Sqrt(Math.Pow((p.X - 220) / 220, 2) + Math.Pow((p.Y - 110) / 110, 2)), 0.92, 1.06));
    }

    [Fact]
    public void Double_bulle_un_seul_cote_trace_ne_prend_que_ce_cote()
    {
        using var img = Fused();
        AssertBoxes(BubbleTracer.Snap(img, new Box(140, 240, 500, 210)), First);
        AssertBoxes(BubbleTracer.Snap(img, new Box(330, 430, 450, 200)), Second);
        AssertBoxes(BubbleTracer.Snap(img, new Box(410, 470, 260, 100)), Second); // texte seul
    }

    [Fact]
    public void Double_bulle_tracee_en_entier_donne_deux_cadres()
    {
        using var img = Fused();
        AssertBoxes(BubbleTracer.Snap(img, new Box(130, 230, 650, 400)), First, Second);
    }

    [Fact]
    public void Double_bulle_chaque_contour_reste_de_son_cote()
    {
        using var img = Fused();
        var a = BubbleTracer.Trace(img, First, 0, BubbleKind.Bubble)!;
        var b = BubbleTracer.Trace(img, Second, 0, BubbleKind.Bubble)!;
        Assert.All(a, p => Assert.InRange(p.Y, -4, First.Height + 6));
        Assert.All(b, p => Assert.InRange(p.Y, -6, Second.Height + 4));
        // Fusionnées à la main : un seul contour autour des deux.
        var both = Box.Union(First, Second);
        var all = BubbleTracer.Trace(img, both, 0, BubbleKind.Bubble)!;
        Assert.True(all.Max(p => p.Y) - all.Min(p => p.Y) > both.Height * 0.95);
    }

    [Fact]
    public void Soudure_trop_large_pour_etre_coupee_respecte_la_moitie_tracee()
    {
        // Un seul grand ovale, deux blocs de texte : on ne trace que celui du haut.
        using var img = Page(false, (new Point(400, 400), new Size(230, 200), ["WHERE ARE YOU", "GOING NOW", "", "", "I WILL BE", "RIGHT BACK"]));
        var box = Assert.Single(BubbleTracer.Snap(img, new Box(160, 190, 480, 205)));
        Assert.True(box.Bottom <= 396, box.ToString());
    }

    [Fact]
    public void Deux_bulles_separees_par_un_trait_donnent_deux_cadres()
    {
        using var img = Page(true, (new Point(350, 300), new Size(200, 100), Lines1), (new Point(420, 485), new Size(200, 100), Lines2));
        AssertBoxes(BubbleTracer.Snap(img, new Box(130, 180, 510, 425)), new Box(150, 200, 400, 200), new Box(220, 385, 400, 200));
        AssertBoxes(BubbleTracer.Snap(img, new Box(140, 190, 420, 215)), new Box(150, 200, 400, 200));
    }

    [Fact]
    public void Trace_qui_mord_a_peine_sur_une_bulle_reste_tel_quel()
    {
        using var img = Simple();
        Assert.Empty(BubbleTracer.Snap(img, new Box(300, 130, 200, 200)));
    }

    [Fact]
    public void Bulle_grisee_sur_fond_sombre_est_accrochee()
    {
        // Bulle un peu transparente sur un dessin sombre : gris clair, que la détection automatique ne voit pas.
        using var img = new Mat(900, 900, MatType.CV_8UC3, new Scalar(50, 35, 30));
        img.Ellipse(new Point(400, 400), new Size(200, 110), 0, 0, 360, Scalar.All(208), -1, LineTypes.AntiAlias);
        img.PutText("OKAY, NOW", new Point(320, 405), HersheyFonts.HersheySimplex, 0.9, Scalar.All(0), 2, LineTypes.AntiAlias);
        AssertBoxes(BubbleTracer.Snap(img, new Box(170, 260, 450, 270)), new Box(200, 290, 400, 220));
    }

    [Fact]
    public void Texte_libre_garde_le_rectangle_trace()
    {
        using var img = new Mat(900, 900, MatType.CV_8UC3, Drawing);
        Cv2.Randn(img, Drawing, Scalar.All(25));
        img.PutText("FINAL BLOW", new Point(150, 450), HersheyFonts.HersheyDuplex, 3, Scalar.All(0), 22, LineTypes.AntiAlias);
        img.PutText("FINAL BLOW", new Point(150, 450), HersheyFonts.HersheyDuplex, 3, Scalar.All(255), 10, LineTypes.AntiAlias);
        Assert.Empty(BubbleTracer.Snap(img, new Box(130, 360, 620, 120)));
        Assert.Null(BubbleTracer.Trace(img, new Box(130, 360, 620, 120), 0, BubbleKind.Auto));

        // Texte noir posé directement sur une grande zone blanche : pas de bulle fermée autour.
        using var white = new Mat(900, 900, MatType.CV_8UC3, Scalar.All(255));
        white.PutText("MEANWHILE", new Point(300, 450), HersheyFonts.HersheySimplex, 1, Scalar.All(0), 2, LineTypes.AntiAlias);
        Assert.Empty(BubbleTracer.Snap(white, new Box(280, 410, 220, 60)));
    }

    [Theory]
    [InlineData("bulle-herissee.png")]
    [InlineData("bord-de-case.png")]
    [InlineData("webtoon-page.png")]
    [InlineData("bulles-rectangulaires.png")]
    public void Vraies_bulles_detectees_ont_un_contour(string fixture)
    {
        using var img = Cv2.ImRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture));
        using var view = img.Clone();
        var boxes = new ContourBubbleDetector().Detect(img).Select(d => d.Box).ToList();
        if (boxes.Count == 0) boxes.Add(new Box(0, 0, img.Width, img.Height));
        var traced = 0;
        foreach (var box in boxes)
        {
            var points = BubbleTracer.Trace(img, box, 0, BubbleKind.Bubble);
            var loose = box.Inflate(box.Width / 12, box.Height / 12);
            var snapped = BubbleTracer.Snap(img, loose);
            output.WriteLine($"{box} contour={points?.Count} tracé={string.Join(" + ", snapped)}");
            view.Rectangle(new Rect(loose.X, loose.Y, loose.Width, loose.Height), new Scalar(255, 160, 0), 1);
            foreach (var s in snapped) view.Rectangle(new Rect(s.X, s.Y, s.Width, s.Height), new Scalar(0, 160, 0), 1);
            if (points is null) continue;
            traced++;
            view.Polylines([points.Select(p => new Point(p.X + box.X, p.Y + box.Y))], true, new Scalar(0, 0, 255), 2);
        }
        if (Environment.GetEnvironmentVariable("AUTOTRAD_APERCU") is { Length: > 0 } dir)
            view.SaveImage(Path.Combine(dir, "contour-" + fixture));
        Assert.Equal(boxes.Count, traced);
    }
}
