using AutoTrad.Core.Analysis;
using OpenCvSharp;

namespace AutoTrad.Core.Inpainting;

/// <summary>
/// Repeint les lettres d'une seule couleur, celle du fond juste autour d'elles, quel que soit ce fond.
/// Choisi à la main pour une bulle dont le fond est uni mais n'a pas été reconnu comme tel.
/// </summary>
public sealed class FlatTextEraser : ITextEraser
{
    public void Erase(Mat image, BubbleShape shape)
    {
        if (shape.LetterCount == 0) return;
        var b = shape.Bounds;
        using var roi = new Mat(image, new Rect(b.X, b.Y, b.Width, b.Height));
        using var mask = OpenCvTextEraser.BuildMask(shape, 3);
        if (Cv2.CountNonZero(mask) == 0) return;

        // Anneau autour des lettres : la médiane ignore les quelques traits de dessin ou de contour qu'il croise.
        using var ring = mask.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(13, 13)));
        Cv2.Subtract(ring, mask, ring);
        Cv2.BitwiseAnd(ring, shape.Interior, ring);
        roi.SetTo(Cv2.CountNonZero(ring) > 0 ? FreeText.MedianColor(roi, ring, new Rect(0, 0, roi.Width, roi.Height)) : shape.Background, mask);
    }
}
