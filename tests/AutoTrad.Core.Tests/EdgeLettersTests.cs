using AutoTrad.Core.Analysis;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using OpenCvSharp;
using Xunit.Abstractions;

namespace AutoTrad.Core.Tests;

/// <summary>
/// Cas envoyé par David (Fixtures/lettres-contre-la-pointe.png, capture de l'appli) : le point de « CULTIVATE. » touche
/// la pointe de la bulle. Le mot, relié au contour, était pris pour l'extérieur de la bulle et restait affiché
/// quel que soit l'effacement choisi.
/// </summary>
public class EdgeLettersTests(ITestOutputHelper output)
{
    private static readonly string FixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "lettres-contre-la-pointe.png");

    private static int Dark(Mat image, Rect zone, double level = 110)
    {
        using var part = new Mat(image, zone);
        using var gray = part.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var dark = gray.Threshold(level, 255, ThresholdTypes.BinaryInv);
        return Cv2.CountNonZero(dark);
    }

    private static Rect Scaled(int x, int y, int w, int h, int s) => new(x * s, y * s, w * s, h * s);

    [Theory]
    [InlineData(1, false), InlineData(2, false), InlineData(3, false), InlineData(4, false)]
    [InlineData(1, true), InlineData(2, true), InlineData(3, true), InlineData(4, true)]
    public void Le_mot_contre_la_pointe_est_efface(int scale, bool flat)
    {
        using var source = Cv2.ImRead(FixturePath);
        using var img = source.Resize(new Size(), scale, scale, InterpolationFlags.Cubic);
        using var original = img.Clone();
        var lastLine = Scaled(55, 94, 128, 14, scale);
        Assert.True(Dark(img, lastLine) > 100 * scale * scale);

        using (var shape = BubbleShape.Analyze(img, new Box(8 * scale, 24 * scale, 231 * scale, 104 * scale)))
        {
            output.WriteLine($"x{scale} : {shape.LetterCount} lettres");
            if (flat) new FlatTextEraser().Erase(img, shape); else new OpenCvTextEraser().Erase(img, shape);
        }
        Assert.Equal(0, Dark(img, lastLine));
        // La pointe de la bulle, elle, reste intacte.
        var tail = Scaled(187, 108, 12, 9, scale);
        using var before = new Mat(original, tail);
        using var after = new Mat(img, tail);
        Assert.Equal(0, Cv2.Norm(before, after, NormTypes.INF));
    }

    /// <summary>Le texte d'une bulle voisine et les traits du dessin, de l'autre côté du contour, ne sont pas pris.</summary>
    [Fact]
    public void Rien_n_est_pris_de_l_autre_cote_du_contour()
    {
        using var img = new Mat(new Size(620, 420), MatType.CV_8UC3, Scalar.All(255));
        img.Ellipse(new Point(300, 180), new Size(220, 120), 0, 0, 360, Scalar.All(0), 3, LineTypes.AntiAlias);
        img.PutText("HELLO THERE", new Point(190, 190), HersheyFonts.HersheyDuplex, 1, Scalar.All(0), 3, LineTypes.AntiAlias);
        // Voisine posée par-dessus le coin bas droit, son texte à la hauteur d'une ligne de la première.
        img.Ellipse(new Point(470, 260), new Size(120, 80), 0, 0, 360, Scalar.All(255), -1);
        img.Ellipse(new Point(470, 260), new Size(120, 80), 0, 0, 360, Scalar.All(0), 3, LineTypes.AntiAlias);
        img.PutText("YES...", new Point(375, 240), HersheyFonts.HersheyDuplex, 1, Scalar.All(0), 3, LineTypes.AntiAlias);
        using var original = img.Clone();

        using (var shape = BubbleShape.Analyze(img, new Box(76, 56, 448, 248))) new OpenCvTextEraser().Erase(img, shape);
        Assert.Equal(0, Dark(img, new Rect(185, 160, 210, 25)));
        var neighbour = new Rect(375, 215, 150, 30);
        Assert.Equal(Dark(original, neighbour), Dark(img, neighbour));
    }
}
