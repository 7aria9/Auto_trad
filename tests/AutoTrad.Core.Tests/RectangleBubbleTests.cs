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
    [InlineData(1.0)]
    [InlineData(2.0)]
    public void Toutes_les_lettres_sont_dans_le_masque_a_effacer(double scale)
    {
        using var source = Cv2.ImRead(FixturePath);
        using var img = source.Resize(new Size(), scale, scale, InterpolationFlags.Cubic);
        using var gray = img.CvtColor(ColorConversionCodes.BGR2GRAY);
        foreach (var box in new ContourBubbleDetector().Detect(img).Select(d => d.Box))
        {
            using var shape = BubbleShape.Analyze(img, box);
            // Tout l'intérieur du cadre, sans le bord ni les coins arrondis.
            int dx = (int)(8 * scale), dy = (int)(2 * scale);
            var inside = new Rect(box.X + dx, box.Y + dy, box.Width - 2 * dx, box.Height - 2 * dy);
            using var roi = new Mat(gray, inside);
            using var dark = roi.Threshold(110, 255, ThresholdTypes.BinaryInv);
            using var mask = new Mat(shape.TextMask, new Rect(inside.X - shape.Bounds.X, inside.Y - shape.Bounds.Y, inside.Width, inside.Height));
            var total = Cv2.CountNonZero(dark);
            Cv2.Subtract(dark, mask, dark);
            output.WriteLine($"{box} : {Cv2.CountNonZero(dark)} pixels sombres oubliés sur {total}");
            Assert.True(Cv2.CountNonZero(dark) <= total * 0.01);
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
        // 14 lettres, dont certaines se touchent.
        Assert.True(shape.LetterCount >= 8, $"{shape.LetterCount} lettres");
        using var gray = new Mat(img, new Rect(158, 253, 250, 24)).CvtColor(ColorConversionCodes.BGR2GRAY);
        using var dark = gray.Threshold(110, 255, ThresholdTypes.BinaryInv);
        using var mask = new Mat(shape.TextMask, new Rect(158 - shape.Bounds.X, 253 - shape.Bounds.Y, 250, 24));
        Cv2.Subtract(dark, mask, dark);
        Assert.Equal(0, Cv2.CountNonZero(dark));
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
