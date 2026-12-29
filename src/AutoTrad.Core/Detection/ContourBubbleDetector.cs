using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Detection;

/// <summary>
/// Détecteur heuristique sans modèle : cherche les zones claires et fermées (bulles blanches)
/// qui contiennent des pixels sombres (le texte). Sert de solution de repli quand aucun
/// modèle YOLO n'est fourni. Fonctionne bien sur les bulles blanches classiques des manhwa.
/// </summary>
public sealed class ContourBubbleDetector : IBubbleDetector
{
    public int BrightThreshold { get; init; } = RectangleFinder.BrightThreshold;
    public double MinAreaRatio { get; init; } = 0.0015;
    public double MaxAreaRatio { get; init; } = 0.35;
    public double MinFillRatio { get; init; } = 0.45;
    public double MinTextRatio { get; init; } = 0.005;
    public double MaxTextRatio { get; init; } = 0.45;

    public IReadOnlyList<(Box Box, float Confidence)> Detect(Mat image)
    {
        using var gray = image.Channels() == 1 ? image.Clone() : image.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var bright = gray.Threshold(BrightThreshold, 255, ThresholdTypes.Binary);
        // Érosion légère : sépare deux bulles qui se touchent, ou une bulle et la marge blanche entre deux cases,
        // quand le contour qui les sépare est fin ou anticrénelé.
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        using var separated = bright.Erode(kernel, iterations: 2);
        RemoveGutterRows(separated);

        Cv2.FindContours(separated, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        // Surface de référence : un « écran » de lecture, pour que les longues bandes webtoon ne faussent pas les seuils.
        var imageArea = (double)image.Width * Math.Min(image.Height, image.Width * 1.5);
        var results = new List<(Box, float)>();
        foreach (var contour in contours)
        {
            var rect = Cv2.BoundingRect(contour);
            var area = Cv2.ContourArea(contour);
            if (area < imageArea * MinAreaRatio || area > imageArea * MaxAreaRatio) continue;
            var fill = area / Math.Max(1, rect.Width * rect.Height);
            if (fill < MinFillRatio) continue;
            if (rect.Width < 20 || rect.Height < 15) continue;
            // Zone qui traverse toute la largeur : marge blanche entre deux cases, pas une bulle.
            if (rect.X <= 2 && rect.Right >= image.Width - 2) continue;
            // On rend les 2 pixels retirés par l'érosion.
            rect = new Rect(rect.X - 2, rect.Y - 2, rect.Width + 4, rect.Height + 4).Intersect(new Rect(0, 0, image.Width, image.Height));

            // La bulle doit contenir du texte : proportion de pixels sombres dans le contour rempli.
            using var mask = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
            Cv2.DrawContours(mask, new[] { contour }, -1, Scalar.All(255), thickness: -1);
            using var roiMask = new Mat(mask, rect);
            using var roiGray = new Mat(gray, rect);
            using var dark = roiGray.Threshold(110, 255, ThresholdTypes.BinaryInv);
            Cv2.BitwiseAnd(dark, roiMask, dark);
            var textRatio = Cv2.CountNonZero(dark) / Math.Max(1.0, Cv2.CountNonZero(roiMask));
            if (textRatio < MinTextRatio || textRatio > MaxTextRatio) continue;

            var confidence = (float)Math.Clamp(fill, 0, 1);
            results.Add((new Box(rect.X, rect.Y, rect.Width, rect.Height), confidence));
        }

        // Bulles rectangulaires au texte serré, que l'érosion ci-dessus casse en morceaux.
        var rectangles = RectangleFinder.Find(gray, bright, imageArea * MinAreaRatio, imageArea * MaxAreaRatio, RemoveGutterRows);
        return Nms.Apply(RectangleFinder.Merge(results, rectangles), 0.3);
    }

    /// <summary>
    /// Les marges blanches entre deux cases (lignes presque entièrement claires) sont retirées du masque :
    /// une bulle sans contour qui déborde dans la marge reste ainsi une zone séparée au lieu d'être absorbée.
    /// </summary>
    private static void RemoveGutterRows(Mat bright)
    {
        using var rowSums = new Mat();
        Cv2.Reduce(bright, rowSums, ReduceDimension.Column, ReduceTypes.Avg, MatType.CV_32F);
        var threshold = 255 * 0.97f;
        for (var y = 0; y < bright.Rows; y++)
            if (rowSums.At<float>(y, 0) >= threshold) bright.Row(y).SetTo(Scalar.All(0));
    }
}
