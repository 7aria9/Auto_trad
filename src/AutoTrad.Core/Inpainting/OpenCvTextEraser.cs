using AutoTrad.Core.Analysis;
using OpenCvSharp;

namespace AutoTrad.Core.Inpainting;

/// <summary>
/// Efface uniquement les lettres repérées par <see cref="BubbleShape"/> (jamais le contour de la bulle
/// ni le dessin autour). Fond uni : on repeint avec la couleur du fond. Sinon : inpainting OpenCV (Telea).
/// </summary>
public sealed class OpenCvTextEraser : ITextEraser
{
    /// <summary>Élargissement du masque des lettres, pour couvrir l'anticrénelage.</summary>
    public int Dilation { get; init; } = 3;

    public void Erase(Mat image, BubbleShape shape) => Erase(image, shape, shape.UniformBackground);

    public void Rebuild(Mat image, BubbleShape shape) => Erase(image, shape, false);

    private void Erase(Mat image, BubbleShape shape, bool flat)
    {
        if (shape.LetterCount == 0) return;
        var b = shape.Bounds;
        using var roi = new Mat(image, new Rect(b.X, b.Y, b.Width, b.Height));

        using var mask = BuildMask(shape, Dilation);
        if (Cv2.CountNonZero(mask) == 0) return;

        if (shape.IsFreeText)
        {
            EraseLarge(roi, mask);
        }
        else if (flat)
        {
            roi.SetTo(shape.Background, mask);
        }
        else
        {
            using var result = new Mat();
            Cv2.Inpaint(roi, mask, result, 5, InpaintTypes.Telea);
            result.CopyTo(roi);
        }
    }

    /// <summary>
    /// Masque des pixels à effacer, dans le repère de <see cref="BubbleShape.Bounds"/> : les lettres un peu élargies
    /// (anticrénelage), jamais hors de l'intérieur de la bulle.
    /// </summary>
    internal static Mat BuildMask(BubbleShape shape, int dilation)
    {
        var mask = shape.EraseMask?.Clone()
                   ?? shape.TextMask.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * dilation + 1, 2 * dilation + 1)));
        Cv2.BitwiseAnd(mask, shape.Interior, mask);
        return mask;
    }

    /// <summary>
    /// Grandes lettres sur le dessin (titres) : l'inpainting à pleine résolution laisse des taches.
    /// On reconstruit le fond à basse résolution (dégradé lisse), puis on le fond dans l'image avec un bord adouci.
    /// </summary>
    internal static void EraseLarge(Mat roi, Mat mask)
    {
        const double f = 0.25;
        using var small = roi.Resize(new Size(), f, f, InterpolationFlags.Area);
        using var grown = mask.Dilate(Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5)));
        using var smallMask = grown.Resize(small.Size(), 0, 0, InterpolationFlags.Area);
        Cv2.Threshold(smallMask, smallMask, 0, 255, ThresholdTypes.Binary);
        using var filled = new Mat();
        Cv2.Inpaint(small, smallMask, filled, 6, InpaintTypes.NS);
        using var background = filled.Resize(roi.Size(), 0, 0, InterpolationFlags.Cubic);

        // Mélange : 1 dans le masque, décroissance douce sur quelques pixels autour.
        using var hard = new Mat();
        grown.ConvertTo(hard, MatType.CV_32FC1, 1 / 255.0);
        using var soft = new Mat();
        Cv2.GaussianBlur(hard, soft, new Size(0, 0), 4);
        using var alpha = new Mat();
        Cv2.Max(soft, hard, alpha);
        using var alpha3 = new Mat();
        Cv2.Merge([alpha, alpha, alpha], alpha3);
        using var src = new Mat(); roi.ConvertTo(src, MatType.CV_32FC3);
        using var bg = new Mat(); background.ConvertTo(bg, MatType.CV_32FC3);
        using var inv = new Mat(); Cv2.Subtract(Scalar.All(1), alpha3, inv);
        using var a = new Mat(); Cv2.Multiply(bg, alpha3, a);
        using var b = new Mat(); Cv2.Multiply(src, inv, b);
        using var blended = new Mat();
        Cv2.Add(a, b, blended);
        blended.ConvertTo(roi, MatType.CV_8UC3);
    }
}
