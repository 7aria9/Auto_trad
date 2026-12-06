using OpenCvSharp;

namespace AutoTrad.Core.Inpainting;

public static class BubbleMask
{
    /// <summary>Masque de l'intérieur de la bulle. Repli : rectangle réduit de 8 % si la bulle n'est pas claire.</summary>
    public static Mat Interior(Mat gray, int brightThreshold = 200)
    {
        var interior = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
        using var bright = gray.Threshold(brightThreshold, 255, ThresholdTypes.Binary);
        // Fermeture assez large pour relier les zones claires coupées par les lettres.
        var k = Math.Max(3, Math.Min(gray.Width, gray.Height) / 12) | 1;
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(k, k));
        // Bordure noire : sinon OpenCV considère l'extérieur comme clair et la zone déborde sur le contour.
        using var padded = new Mat();
        Cv2.CopyMakeBorder(bright, padded, k, k, k, k, BorderTypes.Constant, Scalar.All(0));
        using var closedPadded = padded.MorphologyEx(MorphTypes.Close, kernel, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
        using var closed = new Mat(closedPadded, new Rect(k, k, gray.Width, gray.Height));
        Cv2.FindContours(closed, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        var largest = contours.OrderByDescending(c => Cv2.ContourArea(c)).FirstOrDefault();
        if (largest is not null && Cv2.ContourArea(largest) > 0.25 * gray.Width * gray.Height)
        {
            Cv2.DrawContours(interior, new[] { largest }, -1, Scalar.All(255), thickness: -1);
            using var erodeKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(5, 5));
            Cv2.Erode(interior, interior, erodeKernel, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
        }
        else
        {
            var mx = (int)(gray.Width * 0.08);
            var my = (int)(gray.Height * 0.08);
            interior.Rectangle(new Rect(mx, my, gray.Width - 2 * mx, gray.Height - 2 * my), Scalar.All(255), -1);
        }
        return interior;
    }
}
