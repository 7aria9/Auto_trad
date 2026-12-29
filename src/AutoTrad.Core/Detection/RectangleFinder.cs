using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Detection;

/// <summary>
/// Cherche les bulles rectangulaires (cartouches de narration, bulles à coins arrondis). Leur texte arrive souvent
/// à quelques pixels du bord : une fois le masque érodé, les lettres ouvrent le contour et le blanc se casse en
/// morceaux que <see cref="ContourBubbleDetector"/> rejette. Ici on remplit d'abord les lettres, tant que le liseré
/// blanc autour d'elles est entier, puis on ne garde que les vrais rectangles, délimités sur leurs quatre côtés.
/// </summary>
internal static class RectangleFinder
{
    /// <summary>Part du rectangle englobant que la forme doit remplir (un ovale en remplit 0,79).</summary>
    private const double MinFill = 0.88;
    private const double MinBright = 0.5;
    private const double MinText = 0.02, MaxText = 0.45;
    /// <summary>Part de chaque côté qui doit être bordée par autre chose que du blanc.</summary>
    private const double MinSide = 0.7;
    private const int SideDepth = 4;

    public const int BrightThreshold = 225;

    /// <summary>Bulle rectangulaire : cadre, part du cadre remplie et contour (coins arrondis compris).</summary>
    /// <param name="Erosion">Pixels retirés au contour (le cadre, lui, est déjà corrigé).</param>
    private readonly record struct Rectangle(Rect Rect, double Fill, Point[] Contour, int Erosion);

    /// <param name="bright">Masque des pixels clairs, non érodé.</param>
    /// <param name="cleanMask">Retire les marges blanches entre les cases d'un masque.</param>
    public static List<(Box Box, float Confidence)> Find(Mat gray, Mat bright, double minArea, double maxArea, Action<Mat> cleanMask)
    {
        var found = Locate(gray, bright, minArea, maxArea, OpeningSize(gray.Width), cleanMask)
            .Select(r => (new Box(r.Rect.X, r.Rect.Y, r.Rect.Width, r.Rect.Height), (float)Math.Clamp(r.Fill, 0, 1)))
            .ToList();
        return Nms.Apply(found, 0.3);
    }

    /// <summary>
    /// Bulle rectangulaire que désigne <paramref name="frame"/> : son cadre et son intérieur plein, lettres comprises
    /// même à un pixel du bord. Null si le cadre ne désigne pas un rectangle blanc délimité sur ses quatre côtés.
    /// L'intérieur est relatif à la zone retournée, qui contient le cadre et la bulle.
    /// </summary>
    public static (Box Area, Mat Interior)? InteriorOf(Mat image, Box frame)
    {
        if (frame.Width < 20 || frame.Height < 15) return null;
        var margin = Math.Max(12, Math.Min(frame.Width, frame.Height) / 4);
        var around = frame.Inflate(margin, margin).Clamp(image.Width, image.Height);
        using var roi = new Mat(image, new Rect(around.X, around.Y, around.Width, around.Height));
        using var gray = roi.Channels() == 1 ? roi.Clone() : roi.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var bright = gray.Threshold(BrightThreshold, 255, ThresholdTypes.Binary);
        var local = new Box(frame.X - around.X, frame.Y - around.Y, frame.Width, frame.Height);

        var best = Locate(gray, bright, frame.Area * 0.4, double.MaxValue, OpeningSize(image.Width), null)
            .Select(r => (Rectangle: r, Match: new Box(r.Rect.X, r.Rect.Y, r.Rect.Width, r.Rect.Height).IoU(local)))
            .Where(c => c.Match >= 0.6)
            .OrderByDescending(c => c.Match)
            .FirstOrDefault();
        if (best.Match == 0) return null;

        using var mask = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
        // Enveloppe convexe : une lettre qui touche le bord y creuse une encoche, et ne serait ni lue ni effacée.
        Cv2.DrawContours(mask, new[] { Cv2.ConvexHull(best.Rectangle.Contour) }, -1, Scalar.All(255), thickness: -1);
        if (best.Rectangle.Erosion > 0)
        {
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
            Cv2.Dilate(mask, mask, kernel, iterations: best.Rectangle.Erosion);
        }
        var rect = best.Rectangle.Rect;
        var area = Box.Union(local, new Box(rect.X, rect.Y, rect.Width, rect.Height).Inflate(2, 2)).Clamp(gray.Width, gray.Height);
        var interior = new Mat(mask, new Rect(area.X, area.Y, area.Width, area.Height)).Clone();
        return (new Box(area.X + around.X, area.Y + around.Y, area.Width, area.Height), interior);
    }

    private static int OpeningSize(int imageWidth) => Math.Max(7, (int)Math.Round(imageWidth * 0.012)) | 1;

    private static List<Rectangle> Locate(Mat gray, Mat bright, double minArea, double maxArea, int openingSize, Action<Mat>? cleanMask)
    {
        var found = new List<Rectangle>();
        // Ouverture après remplissage : détache le rectangle d'une zone blanche du dessin qui le touche (vêtement, reflet…).
        using var opening = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(openingSize, openingSize));
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));

        for (var erosion = 0; erosion <= 1; erosion++)
        {
            using var mask = erosion == 0 ? bright.Clone() : bright.Erode(kernel, iterations: erosion);
            cleanMask?.Invoke(mask);
            Cv2.FindContours(mask, out var zones, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            var large = zones.Where(z => Cv2.ContourArea(z) >= minArea / 2).ToArray();
            if (large.Length == 0) continue;

            using var filled = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
            Cv2.DrawContours(filled, large, -1, Scalar.All(255), thickness: -1);
            Cv2.MorphologyEx(filled, filled, MorphTypes.Open, opening);

            Cv2.FindContours(filled, out var shapes, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            foreach (var shape in shapes)
            {
                var area = Cv2.ContourArea(shape);
                if (area < minArea || area > maxArea) continue;
                var rect = Cv2.BoundingRect(shape);
                if (rect.Width < 20 || rect.Height < 15) continue;
                if (rect.X <= 2 && rect.Right >= gray.Width - 2) continue;
                var fill = area / (rect.Width * rect.Height);
                if (fill < MinFill) continue;
                rect.Inflate(erosion, erosion);
                rect = rect.Intersect(new Rect(0, 0, gray.Width, gray.Height));

                using var inside = new Mat(gray, rect);
                using var dark = inside.Threshold(110, 255, ThresholdTypes.BinaryInv);
                using var white = new Mat(bright, rect);
                double total = rect.Width * rect.Height;
                if (Cv2.CountNonZero(dark) / total is < MinText or > MaxText) continue;
                if (Cv2.CountNonZero(white) / total < MinBright) continue;
                if (!HasFourSides(bright, rect)) continue;
                found.Add(new Rectangle(rect, fill, shape, erosion));
            }
        }
        return found;
    }

    /// <summary>
    /// Ajoute les rectangles aux bulles déjà trouvées. Une bulle déjà bien cadrée reste telle quelle ;
    /// les morceaux d'un rectangle cassé par ses lettres sont remplacés par le rectangle entier.
    /// </summary>
    public static List<(Box Box, float Confidence)> Merge(
        IReadOnlyList<(Box Box, float Confidence)> bubbles, IReadOnlyList<(Box Box, float Confidence)> rectangles)
    {
        var added = rectangles
            .Where(r => !bubbles.Any(b => b.Box.IoU(r.Box) >= 0.7 || Covered(r.Box, b.Box) >= 0.7))
            .ToList();
        return bubbles.Where(b => !added.Any(r => Covered(b.Box, r.Box) >= 0.7)).Concat(added).ToList();
    }

    /// <summary>Part de <paramref name="box"/> recouverte par <paramref name="other"/>.</summary>
    private static double Covered(Box box, Box other)
    {
        var width = Math.Min(box.Right, other.Right) - Math.Max(box.X, other.X);
        var height = Math.Min(box.Bottom, other.Bottom) - Math.Max(box.Y, other.Y);
        return width <= 0 || height <= 0 ? 0 : (double)width * height / ((double)box.Width * box.Height);
    }

    /// <summary>
    /// Chaque côté est-il un vrai bord (contour ou dessin juste derrière) ? Écarte les lignes de texte
    /// découpées dans une grande zone blanche. Un côté posé sur le bord de l'image compte comme un bord.
    /// </summary>
    private static bool HasFourSides(Mat bright, Rect r)
    {
        var left = Math.Max(0, r.X - SideDepth);
        var top = Math.Max(0, r.Y - SideDepth);
        var right = Math.Min(bright.Width, r.Right + SideDepth);
        var bottom = Math.Min(bright.Height, r.Bottom + SideDepth);
        return IsEdge(new Rect(left, r.Y, r.X - left, r.Height), ReduceDimension.Column)
            && IsEdge(new Rect(r.Right, r.Y, right - r.Right, r.Height), ReduceDimension.Column)
            && IsEdge(new Rect(r.X, top, r.Width, r.Y - top), ReduceDimension.Row)
            && IsEdge(new Rect(r.X, r.Bottom, r.Width, bottom - r.Bottom), ReduceDimension.Row);

        bool IsEdge(Rect strip, ReduceDimension across)
        {
            if (strip.Width <= 0 || strip.Height <= 0) return true;
            using var pixels = new Mat(bright, strip);
            using var darkest = new Mat();
            Cv2.Reduce(pixels, darkest, across, ReduceTypes.Min, MatType.CV_8U);
            return 1 - Cv2.CountNonZero(darkest) / (double)darkest.Total() >= MinSide;
        }
    }
}
