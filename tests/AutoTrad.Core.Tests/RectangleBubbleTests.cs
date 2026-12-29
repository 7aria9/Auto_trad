using AutoTrad.Core.Analysis;
using AutoTrad.Core.Detection;
using AutoTrad.Core.Models;
using OpenCvSharp;
using Xunit.Abstractions;

namespace AutoTrad.Core.Tests;

/// <summary>
/// Bulles rectangulaires de la capture de David (Fixtures/bulles-rectangulaires.png) : le texte arrive à un ou deux
/// pixels du bord, les lettres cassaient le blanc de la bulle en morceaux et l'analyse n'en trouvait aucune.
/// </summary>
public class RectangleBubbleTests(ITestOutputHelper output)
{
    private static readonly string FixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "bulles-rectangulaires.png");
    private static readonly Box[] Expected = [new(503, 24, 202, 79), new(93, 139, 388, 37), new(419, 300, 254, 57)];

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void Les_trois_rectangles_sont_trouves_une_seule_fois(double scale)
    {
        using var source = Cv2.ImRead(FixturePath);
        using var img = source.Resize(new Size(), scale, scale, InterpolationFlags.Cubic);
        var found = new ContourBubbleDetector().Detect(img).Select(d => d.Box).ToList();
        foreach (var b in found) output.WriteLine(b.ToString());

        foreach (var e in Expected)
        {
            var box = new Box((int)(e.X * scale), (int)(e.Y * scale), (int)(e.Width * scale), (int)(e.Height * scale));
            Assert.Single(found, f => f.IoU(box) > 0.9);
            Assert.Single(found, f => f.X < box.Right && box.X < f.Right && f.Y < box.Bottom && box.Y < f.Bottom);
        }
    }

    [Fact]
    public void La_ligne_collee_au_bord_fait_partie_du_texte()
    {
        using var img = Cv2.ImRead(FixturePath);
        foreach (var box in Expected)
        {
            using var shape = BubbleShape.Analyze(img, box);
            var text = Cv2.BoundingRect(shape.TextMask);
            var bottom = shape.Bounds.Y + text.Bottom;
            output.WriteLine($"{box} : {shape.LetterCount} lettres, bas du texte {bottom}");
            // La dernière ligne descend à moins de 6 px du bas de la bulle.
            Assert.InRange(bottom, box.Bottom - 6, box.Bottom);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cartouche_d_une_ligne_au_texte_serre(bool outlined)
    {
        using var img = new Mat(600, 600, MatType.CV_8UC3, new Scalar(90, 120, 150));
        var rect = new Rect(150, 250, 270, 30);
        img.Rectangle(rect, Scalar.White, -1);
        if (outlined) img.Rectangle(rect, Scalar.Black, 1);
        img.PutText("THREE DAYS LATER", new Point(158, 273), HersheyFonts.HersheyDuplex, 0.85, Scalar.Black, 2, LineTypes.AntiAlias);

        var found = Assert.Single(new ContourBubbleDetector().Detect(img)).Box;
        Assert.True(found.IoU(new Box(rect.X, rect.Y, rect.Width, rect.Height)) > 0.85, found.ToString());
        using var shape = BubbleShape.Analyze(img, found);
        Assert.True(shape.LetterCount >= 12, $"{shape.LetterCount} lettres");
    }

    [Fact]
    public void Lignes_de_texte_sur_fond_blanc_ne_sont_pas_des_rectangles()
    {
        using var img = new Mat(700, 600, MatType.CV_8UC3, Scalar.White);
        img.Rectangle(new Rect(0, 0, 600, 200), new Scalar(80, 90, 100), -1);
        img.Rectangle(new Rect(0, 500, 600, 200), new Scalar(80, 90, 100), -1);
        for (var i = 0; i < 4; i++)
            img.PutText("SOME TEXT IN THE GUTTER", new Point(90, 270 + i * 60), HersheyFonts.HersheyDuplex, 1, Scalar.Black, 2, LineTypes.AntiAlias);
        Assert.Empty(new ContourBubbleDetector().Detect(img));
    }

    [Fact]
    public void Bulle_ovale_inchangee()
    {
        using var img = SyntheticPage.Create();
        var boxes = new ContourBubbleDetector().Detect(img).Select(d => d.Box).ToList();
        Assert.Equal(2, boxes.Count);
        foreach (var box in boxes)
        {
            using var shape = BubbleShape.Analyze(img, box);
            var filled = Cv2.CountNonZero(shape.Interior) / (double)shape.Bounds.Area;
            Assert.InRange(filled, 0.6, 0.85); // un ovale, pas un rectangle
        }
    }
}
