using AutoTrad.Core.Analysis;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using OpenCvSharp;
using Xunit.Abstractions;

namespace AutoTrad.Core.Tests;

/// <summary>
/// Cadre tracé à la main autour du texte seulement (pas de toute la bulle) : les lettres doivent quand même
/// être entièrement effacées, y compris celles qui touchent ou dépassent le bord du cadre.
/// </summary>
public class TightFrameTests(ITestOutputHelper output)
{
    /// <summary>Lettres de la bulle 1 : pixels sombres à l'intérieur de l'ovale (contour exclu).</summary>
    private static Mat LettersOfBubble1(Mat img)
    {
        var r = SyntheticPage.Bubble1;
        using var inside = new Mat(img.Size(), MatType.CV_8UC1, Scalar.All(0));
        inside.Ellipse(new Point(r.X + r.Width / 2, r.Y + r.Height / 2), new Size(r.Width / 2 - 8, r.Height / 2 - 8), 0, 0, 360, Scalar.All(255), -1);
        using var gray = img.CvtColor(ColorConversionCodes.BGR2GRAY);
        var dark = gray.Threshold(160, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(dark, inside, dark);
        return dark;
    }

    public static TheoryData<int> Margins => new() { -6, -3, 0, 4 };

    [Theory]
    [MemberData(nameof(Margins))]
    public void Cadre_serre_autour_du_texte_efface_toutes_les_lettres(int margin)
    {
        using var img = SyntheticPage.Create();
        using var before = LettersOfBubble1(img);
        var text = Cv2.BoundingRect(before);
        // Cadre = le texte seul (négatif : le cadre coupe même le bord des lettres).
        var frame = new Box(text.X - margin, text.Y - margin, text.Width + 2 * margin, text.Height + 2 * margin);

        using (var shape = BubbleShape.Analyze(img, frame)) new OpenCvTextEraser().Erase(img, shape);

        using var after = LettersOfBubble1(img);
        var left = Cv2.CountNonZero(after);
        output.WriteLine($"cadre {frame}, lettres {Cv2.CountNonZero(before)} px, restent {left} px");
        Assert.True(left <= 5, $"{left} px de lettres restent après effacement");
    }

    [Fact]
    public void Cadre_de_bulle_normal_ne_change_pas()
    {
        var r = SyntheticPage.Bubble1;
        using var img = SyntheticPage.Create();
        using var shape = BubbleShape.Analyze(img, new Box(r.X, r.Y, r.Width, r.Height));
        Assert.Equal(new Box(r.X, r.Y, r.Width, r.Height), shape.Bounds);
    }
}
