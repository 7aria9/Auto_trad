using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Inpainting;

/// <summary>
/// Efface le texte d'une bulle.
/// 1. On isole l'intérieur clair de la bulle (plus grande zone claire, trous des lettres comblés),
///    pour ne jamais toucher au contour de la bulle ni au dessin autour.
/// 2. Le texte = pixels sombres à l'intérieur de cette zone, élargis pour couvrir l'anticrénelage.
/// 3. Fond uni (cas le plus fréquent) : on repeint avec la couleur du fond, résultat parfaitement propre.
///    Sinon : inpainting OpenCV (Telea).
/// </summary>
public sealed class OpenCvTextEraser : ITextEraser
{
    public int BrightThreshold { get; init; } = 200;
    public int DarkThreshold { get; init; } = 160;
    public int Dilation { get; init; } = 2;
    /// <summary>Écart-type maximal du fond pour le considérer comme uni.</summary>
    public double UniformStdDev { get; init; } = 12;

    public void Erase(Mat image, Box bubble)
    {
        var b = bubble.Clamp(image.Width, image.Height);
        if (b.Area == 0) return;
        using var roi = new Mat(image, new Rect(b.X, b.Y, b.Width, b.Height));
        using var gray = roi.Channels() == 1 ? roi.Clone() : roi.CvtColor(ColorConversionCodes.BGR2GRAY);

        using var interior = BubbleMask.Interior(gray, BrightThreshold);
        using var mask = gray.Threshold(DarkThreshold, 255, ThresholdTypes.BinaryInv);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * Dilation + 1, 2 * Dilation + 1));
        Cv2.Dilate(mask, mask, kernel);
        Cv2.BitwiseAnd(mask, interior, mask);
        if (Cv2.CountNonZero(mask) == 0) return;

        using var background = new Mat();
        Cv2.BitwiseXor(interior, mask, background);
        Cv2.MeanStdDev(roi, out var mean, out var std, background);
        var maxStd = Math.Max(std.Val0, Math.Max(std.Val1, std.Val2));

        if (maxStd <= UniformStdDev)
        {
            roi.SetTo(mean, mask);
        }
        else
        {
            using var result = new Mat();
            Cv2.Inpaint(roi, mask, result, 5, InpaintTypes.Telea);
            result.CopyTo(roi);
        }
    }
}
