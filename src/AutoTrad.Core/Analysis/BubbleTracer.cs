using AutoTrad.Core.Detection;
using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Analysis;

/// <summary>
/// Suit le bord réel des bulles : contour à afficher à la place du rectangle (<see cref="Trace(Mat, Box, double, BubbleKind)"/>)
/// et accrochage d'un rectangle tracé à la main à la bulle qu'il désigne (<see cref="Snap(Mat, Box)"/>).
/// Garde en mémoire la dernière image utilisée, pour répondre vite pendant la correction des cadres.
/// </summary>
public sealed class BubbleTracer : IDisposable
{
    /// <summary>Une bulle plus de six fois plus grande que le cadre n'est pas ce que l'utilisateur a désigné (case blanche…).</summary>
    private const double MaxGrowth = 6;
    /// <summary>Part du texte hors du cadre à partir de laquelle le cadre ne vise volontairement qu'une partie de la zone.</summary>
    private const double PartialText = 0.4;
    /// <summary>Clarté minimale du fond : une bulle un peu transparente sur un dessin sombre paraît gris moyen.</summary>
    private const double MinLevel = 150;

    private readonly object _lock = new();
    private Mat? _image;
    private string? _path;
    private long _stamp;

    /// <summary>Contours des cadres donnés d'une page, dans le même ordre.</summary>
    public List<BubbleContour> Trace(string imagePath, IReadOnlyList<(Box Bounds, double Angle, BubbleKind Kind)> frames)
    {
        lock (_lock)
        {
            var image = Load(imagePath);
            return frames.Select(f => new BubbleContour(f.Bounds, f.Angle, f.Kind, Trace(image, f.Bounds, f.Angle, f.Kind))).ToList();
        }
    }

    /// <summary>Voir <see cref="Snap(Mat, Box)"/>.</summary>
    public IReadOnlyList<Box> Snap(string imagePath, Box drawn)
    {
        lock (_lock) return Snap(Load(imagePath), drawn);
    }

    /// <summary>
    /// Contour de la bulle que désigne un cadre, en points relatifs au coin du cadre (avant rotation).
    /// Null pour un texte libre ou si aucune bulle fermée n'est trouvée : le cadre garde alors sa forme.
    /// </summary>
    public static IReadOnlyList<(double X, double Y)>? Trace(Mat image, Box frame, double angle, BubbleKind kind)
    {
        if (kind == BubbleKind.FreeText || frame.Width < 8 || frame.Height < 8) return null;
        if (!RotatedPatch.IsRotated(angle)) return TraceStraight(image, frame);
        // Vignette redressée, assez large pour contenir la bulle autour du texte.
        var wide = frame.Inflate(frame.Width / 2, frame.Height / 2);
        using var patch = RotatedPatch.Extract(image, wide, angle);
        var local = new Box(patch.Local.X + frame.X - wide.X, patch.Local.Y + frame.Y - wide.Y, frame.Width, frame.Height);
        return TraceStraight(patch.Image, local);
    }

    private static IReadOnlyList<(double X, double Y)>? TraceStraight(Mat image, Box frame)
    {
        using var shape = FindBubble(image, frame);
        if (shape is null) return null;
        var lobes = DoubleBubble.Lobes(shape);
        try
        {
            // Double bulle : le côté encadré, ou l'ensemble si le cadre couvre tout (bulles fusionnées à la main).
            var area = lobes.Append(shape.Interior).MaxBy(m => BoundsOf(m, shape).IoU(frame))!;
            using var own = area == shape.Interior ? OwnPart(shape, frame) : area.Clone();
            if (own is null || BoundsOf(own, shape).Area > MaxGrowth * frame.Area) return null;
            var points = Outline(own);
            return points?.Select(p => ((double)shape.Bounds.X + p.X - frame.X, (double)shape.Bounds.Y + p.Y - frame.Y)).ToList();
        }
        finally { foreach (var lobe in lobes) lobe.Dispose(); }
    }

    /// <summary>
    /// Cadres ajustés aux bulles que désigne un rectangle tracé à la main, dans l'ordre de lecture. Double bulle : seulement
    /// le côté encadré, ou un cadre par bulle si le rectangle couvre les deux. Liste vide si aucune bulle n'est trouvée
    /// (texte libre, par exemple) : le rectangle est alors à garder tel quel.
    /// </summary>
    public static IReadOnlyList<Box> Snap(Mat image, Box drawn)
    {
        drawn = drawn.Clamp(image.Width, image.Height);
        var found = new List<Box>();
        using (var shape = FindBubble(image, drawn))
            if (shape is not null) found.AddRange(Designated(shape, drawn));

        // Deux bulles voisines séparées par un trait, encadrées ensemble : l'analyse ci-dessus n'en voit qu'une.
        var others = Others(image, drawn)
            .Where(o => found.All(f => BubbleShape.Containment(o, f) < 0.5 && BubbleShape.Containment(f, o) < 0.5))
            .ToList();
        // Sans bulle au centre du tracé, de petites bulles perdues dans un grand cadre ne sont pas ce qui est visé.
        if (found.Count > 0 || others.Sum(o => (double)o.Area) >= 0.35 * drawn.Area) found.AddRange(others);
        return found.OrderBy(b => b.Y).ThenBy(b => b.X).ToList();
    }

    private static IEnumerable<Box> Designated(BubbleShape shape, Box drawn)
    {
        var lobes = DoubleBubble.Lobes(shape);
        try
        {
            if (lobes.Count == 1)
            {
                using var own = OwnPart(shape, drawn);
                return own is null || BoundsOf(own, shape).Area > MaxGrowth * drawn.Area ? [] : [BoundsOf(own, shape)];
            }
            var covered = lobes.Where(l => CoveredBy(l, shape, drawn) >= 0.5).ToList();
            if (covered.Count == 0) covered.Add(lobes.MaxBy(l => BoundsOf(l, shape).IoU(drawn))!);
            return covered.Select(l => BoundsOf(l, shape)).Where(b => b.Area <= MaxGrowth * drawn.Area).ToList();
        }
        finally { foreach (var lobe in lobes) lobe.Dispose(); }
    }

    /// <summary>Bulles entières contenues dans le tracé, trouvées par le détecteur sur la bande de page qui l'entoure.</summary>
    private static List<Box> Others(Mat image, Box drawn)
    {
        var margin = Math.Max(100, drawn.Height / 2);
        var top = Math.Max(0, drawn.Y - margin);
        var bottom = Math.Min(image.Height, drawn.Bottom + margin);
        using var band = new Mat(image, new Rect(0, top, image.Width, bottom - top));
        var detector = new ContourBubbleDetector { MaxAreaRatio = 1 };
        var boxes = new List<Box>();
        foreach (var (local, _) in detector.Detect(band))
        {
            var box = local with { Y = local.Y + top };
            if (BubbleShape.Containment(box, drawn) < 0.75 || box.Area < 0.12 * drawn.Area) continue;
            using var shape = FindBubble(image, box);
            if (shape is not null) boxes.AddRange(Designated(shape, box));
        }
        return boxes;
    }

    /// <summary>Bulle claire et fermée que désigne le cadre, ou null.</summary>
    private static BubbleShape? FindBubble(Mat image, Box frame)
    {
        var shape = BubbleShape.AnalyzeClosed(image, frame);
        if (shape is null) return null;
        if (FreeText.LooksLikeBubble(image, shape, MinLevel)) return shape;
        shape.Dispose();
        return null;
    }

    /// <summary>
    /// Intérieur de la bulle, limité au cadre quand une bonne part du texte est en dehors : l'utilisateur n'a visé qu'une
    /// partie d'une zone blanche (double bulle dont la soudure est trop large pour être reconnue). Null si le cadre ne fait
    /// que mordre sur la bulle.
    /// </summary>
    private static Mat? OwnPart(BubbleShape shape, Box frame)
    {
        var own = shape.Interior.Clone();
        if (CoveredBy(shape.TextMask, shape, frame) >= 1 - PartialText) return own;
        using var inside = FrameMask(shape, frame);
        Cv2.BitwiseAnd(own, inside, own);
        if (Cv2.CountNonZero(own) >= 0.5 * frame.Area && CoveredBy(shape.TextMask, shape, frame) > 0.1) return own;
        own.Dispose();
        return null;
    }

    private static Mat FrameMask(BubbleShape shape, Box frame)
    {
        var mask = new Mat(shape.Interior.Size(), MatType.CV_8UC1, Scalar.All(0));
        mask.Rectangle(new Rect(frame.X - shape.Bounds.X, frame.Y - shape.Bounds.Y, frame.Width, frame.Height), Scalar.All(255), -1);
        return mask;
    }

    /// <summary>Part (0-1) d'un masque de la forme qui se trouve dans le cadre.</summary>
    private static double CoveredBy(Mat mask, BubbleShape shape, Box frame)
    {
        var total = Cv2.CountNonZero(mask);
        if (total == 0) return 0;
        using var inside = FrameMask(shape, frame);
        Cv2.BitwiseAnd(inside, mask, inside);
        return Cv2.CountNonZero(inside) / (double)total;
    }

    private static Box BoundsOf(Mat mask, BubbleShape shape)
    {
        var r = Cv2.BoundingRect(mask);
        return new Box(shape.Bounds.X + r.X, shape.Bounds.Y + r.Y, r.Width, r.Height);
    }

    /// <summary>Contour extérieur d'un masque, sans les encoches creusées par les lettres qui touchent le bord.</summary>
    private static List<Point>? Outline(Mat mask)
    {
        var size = Math.Max(5, Math.Min(mask.Width, mask.Height) / 20) | 1;
        using var padded = mask.CopyMakeBorder(size, size, size, size, BorderTypes.Constant, Scalar.All(0));
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(size, size));
        Cv2.MorphologyEx(padded, padded, MorphTypes.Close, kernel);
        Cv2.FindContours(padded, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxNone);
        if (contours.Length == 0) return null;
        var contour = contours.MaxBy(c => Cv2.ContourArea(c))!;
        // Ovale ou rectangle à peine entamé (texte posé sur le bord) : son enveloppe est la forme dessinée.
        // Une queue, des pointes ou une double bulle creusent bien plus et gardent leur contour exact.
        var hull = Cv2.ConvexHull(contour);
        if (Cv2.ContourArea(contour) >= 0.96 * Cv2.ContourArea(hull)) contour = hull;
        var outline = Cv2.ApproxPolyDP(contour, 0.8, true);
        return outline.Length < 3 ? null : outline.Select(p => new Point(p.X - size, p.Y - size)).ToList();
    }

    private Mat Load(string path)
    {
        var stamp = File.GetLastWriteTimeUtc(path).Ticks;
        if (_image is not null && _path == path && _stamp == stamp) return _image;
        _image?.Dispose();
        _image = null;
        var image = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
        if (image.Empty())
        {
            image.Dispose();
            throw new InvalidDataException($"Image illisible : {path}");
        }
        (_image, _path, _stamp) = (image, path, stamp);
        return image;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _image?.Dispose();
            _image = null;
        }
    }
}
