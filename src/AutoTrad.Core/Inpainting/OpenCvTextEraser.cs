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

    public void Erase(Mat image, BubbleShape shape)
    {
        if (shape.LetterCount == 0) return;
        var b = shape.Bounds;
        using var roi = new Mat(image, new Rect(b.X, b.Y, b.Width, b.Height));

        using var mask = shape.TextMask.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * Dilation + 1, 2 * Dilation + 1)));
        Cv2.BitwiseAnd(mask, shape.Interior, mask);
        if (Cv2.CountNonZero(mask) == 0) return;

        if (shape.UniformBackground)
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
}
