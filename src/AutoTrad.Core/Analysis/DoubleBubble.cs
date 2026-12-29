using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Analysis;

/// <summary>
/// Doubles bulles : deux bulles (ou plus) du même personnage, soudées sans trait entre elles, forment une seule zone
/// blanche et sont donc détectées comme une seule bulle. La traduction était alors écrite d'un bloc à cheval sur les deux.
/// On les reconnaît à leur silhouette : un étranglement (deux creux du contour face à face) qui passe entre deux
/// blocs de texte sans toucher une lettre. La bulle est coupée à cet endroit, un cadre par lobe.
/// </summary>
public static class DoubleBubble
{
    /// <summary>Profondeur minimale d'un creux du contour, en part du petit côté de la bulle.</summary>
    private const double MinNotchDepth = 0.05;
    /// <summary>Largeur maximale du passage entre les deux lobes, en part de la largeur du plus étroit.</summary>
    private const double MaxNeckRatio = 0.88;
    /// <summary>Surface minimale d'un lobe, en part de la bulle entière (une queue de bulle est bien plus petite).</summary>
    private const double MinLobeArea = 0.15;
    /// <summary>Nombre minimal de lettres dans chaque lobe (« NO », « OUI ! »).</summary>
    private const int MinLetters = 2;

    /// <summary>
    /// Cadres des bulles contenues dans <paramref name="box"/>, dans l'ordre de lecture ;
    /// <paramref name="box"/> seul si c'est une bulle simple.
    /// </summary>
    public static IReadOnlyList<Box> Split(Mat image, Box box)
    {
        using var shape = BubbleShape.Analyze(image, box);
        var lobes = Lobes(shape);
        try
        {
            var boxes = lobes
                .Select(l => Cv2.BoundingRect(l))
                .Select(r => new Box(shape.Bounds.X + r.X, shape.Bounds.Y + r.Y, r.Width, r.Height).Clamp(image.Width, image.Height))
                // L'analyse peut déborder du cadre : un lobe surtout en dehors est une voisine, qui a déjà son cadre.
                .Where(b => BubbleShape.Containment(b, box) > 0.6)
                .OrderBy(b => b.Y).ThenBy(b => b.X)
                .ToList();
            return boxes.Count < 2 ? [box] : boxes;
        }
        finally { foreach (var lobe in lobes) lobe.Dispose(); }
    }

    /// <summary>Masques (relatifs à la forme) des bulles soudées dans une forme ; un seul, l'intérieur, pour une bulle simple.</summary>
    internal static List<Mat> Lobes(BubbleShape shape)
    {
        var lobes = new List<Mat>();
        if (shape.LetterCount < 2 * MinLetters || shape.LetterHeight <= 0) lobes.Add(shape.Interior.Clone());
        else Split(shape.Interior.Clone(), shape.TextMask, shape.LetterHeight, lobes, depth: 0);
        return lobes;
    }

    /// <summary>Coupe <paramref name="mask"/> (dont on prend possession) tant qu'on y trouve un étranglement.</summary>
    private static void Split(Mat mask, Mat text, double letterHeight, List<Mat> lobes, int depth)
    {
        if (depth < 3 && Cut(mask, text, letterHeight) is { } parts)
        {
            mask.Dispose();
            Split(parts.A, text, letterHeight, lobes, depth + 1);
            Split(parts.B, text, letterHeight, lobes, depth + 1);
        }
        else lobes.Add(mask);
    }

    /// <summary>Meilleure coupe (passage le plus étroit) entre deux creux du contour, ou null.</summary>
    private static (Mat A, Mat B)? Cut(Mat mask, Mat text, double letterHeight)
    {
        Cv2.FindContours(mask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxNone);
        if (contours.Length == 0) return null;
        var contour = contours.MaxBy(c => Cv2.ContourArea(c))!;
        if (contour.Length < 20) return null;
        var bounds = Cv2.BoundingRect(contour);
        var minDepth = Math.Max(3, MinNotchDepth * Math.Min(bounds.Width, bounds.Height));

        // Creux du contour, les plus profonds d'abord (un contour hérissé en a des dizaines).
        var hull = Cv2.ConvexHullIndices(contour);
        if (hull.Length < 4) return null;
        Array.Sort(hull);
        var notches = Cv2.ConvexityDefects(contour, hull)
            .Select(d => (Index: d.Item2, Depth: d.Item3 / 256.0))
            .Where(d => d.Depth >= minDepth)
            .OrderByDescending(d => d.Depth)
            .Take(8)
            .ToList();

        // Bande de part et d'autre de la coupe où il ne doit y avoir aucune lettre : plus large que l'interligne
        // normal, pour ne jamais couper entre deux lignes du même bloc de texte.
        var clear = Math.Max(3, (int)Math.Round(letterHeight));
        (Point[] A, Point[] B)? best = null;
        var bestRatio = MaxNeckRatio;
        for (var i = 0; i < notches.Count; i++)
        for (var j = i + 1; j < notches.Count; j++)
        {
            var from = Math.Min(notches[i].Index, notches[j].Index);
            var to = Math.Max(notches[i].Index, notches[j].Index);
            Point p = contour[from], q = contour[to];
            var neck = p.DistanceTo(q);
            if (neck < 1) continue;
            var a = contour[from..(to + 1)];
            var b = contour[to..].Concat(contour[..(from + 1)]).ToArray();
            var ratio = neck / Math.Min(Extent(a, p, q), Extent(b, p, q));
            if (ratio >= bestRatio) continue;
            var total = Cv2.ContourArea(contour);
            if (Math.Min(Cv2.ContourArea(a), Cv2.ContourArea(b)) < MinLobeArea * total) continue;
            if (!ClearPassage(text, p, q, clear) || Letters(text, a) < MinLetters || Letters(text, b) < MinLetters) continue;
            best = (a, b);
            bestRatio = ratio;
        }
        return best is { } cut ? (Fill(mask.Size(), cut.A), Fill(mask.Size(), cut.B)) : null;
    }

    /// <summary>Largeur d'un lobe, mesurée parallèlement à la coupe.</summary>
    private static double Extent(Point[] lobe, Point p, Point q)
    {
        var length = p.DistanceTo(q);
        double dx = (q.X - p.X) / length, dy = (q.Y - p.Y) / length;
        var along = lobe.Select(c => c.X * dx + c.Y * dy).ToList();
        return Math.Max(1, along.Max() - along.Min());
    }

    /// <summary>
    /// Une bande sans lettre passe-t-elle entre les deux blocs ? La coupe relie deux creux du contour, mais les textes
    /// débordent parfois un peu dessus : on essaie aussi des bandes légèrement décalées ou inclinées.
    /// </summary>
    private static bool ClearPassage(Mat text, Point p, Point q, int thickness)
    {
        var length = p.DistanceTo(q);
        double nx = -(q.Y - p.Y) / length, ny = (q.X - p.X) / length;
        for (var i = -3; i <= 3; i++)
        for (var j = -3; j <= 3; j++)
        {
            double a = i * thickness / 2.0, b = j * thickness / 2.0;
            using var band = new Mat(text.Size(), MatType.CV_8UC1, Scalar.All(0));
            band.Line(new Point(p.X + nx * a, p.Y + ny * a), new Point(q.X + nx * b, q.Y + ny * b), Scalar.All(255), thickness);
            Cv2.BitwiseAnd(band, text, band);
            if (Cv2.CountNonZero(band) == 0) return true;
        }
        return false;
    }

    private static int Letters(Mat text, Point[] lobe)
    {
        using var mask = Fill(text.Size(), lobe);
        Cv2.BitwiseAnd(mask, text, mask);
        using var labels = new Mat();
        return Cv2.ConnectedComponents(mask, labels, PixelConnectivity.Connectivity8) - 1;
    }

    private static Mat Fill(Size size, Point[] contour)
    {
        var mask = new Mat(size, MatType.CV_8UC1, Scalar.All(0));
        Cv2.DrawContours(mask, new[] { contour }, -1, Scalar.All(255), thickness: -1);
        return mask;
    }
}
