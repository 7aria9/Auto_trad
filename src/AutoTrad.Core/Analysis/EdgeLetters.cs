using OpenCvSharp;

namespace AutoTrad.Core.Analysis;

/// <summary>
/// Lettres collées au contour de la bulle. Un point final qui touche la pointe de la bulle, suivi de lettres
/// serrées, forme une chaîne reliée au contour : la recherche de l'intérieur la prend pour l'extérieur de la bulle,
/// et ces lettres ne seraient ni lues ni effacées. On les retrouve grâce aux lettres déjà connues.
/// </summary>
internal static class EdgeLetters
{
    /// <summary>Ajoute à <paramref name="text"/> et à <paramref name="interior"/> les lettres oubliées au bord.</summary>
    /// <param name="threshold">Niveau de gris sous lequel un pixel est sombre (lettre, contour ou dessin).</param>
    /// <param name="frame">Cadre tracé quand l'analyse se fait sur un cadre agrandi : rien n'est ajouté au-dehors.</param>
    /// <returns>Le nombre de lettres ajoutées.</returns>
    public static int Recover(Mat gray, Mat interior, Mat text, double letterHeight, double threshold, Rect? frame)
    {
        if (letterHeight < 6) return 0;
        var h = letterHeight;
        var page = new Rect(0, 0, gray.Width, gray.Height);
        var allowed = frame is { } f ? f & page : page;

        using var dark = gray.Threshold(threshold, 255, ThresholdTypes.BinaryInv);
        var known = Components(text, null).Select(c => c.Box).ToList();
        if (known.Count < 2) return 0;
        using var added = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
        var count = 0;

        void Add(Mat labels, int label, Rect box)
        {
            using var part = new Mat(labels, box);
            using var pixels = new Mat();
            Cv2.Compare(part, Scalar.All(label), pixels, CmpTypes.EQ);
            using var target = new Mat(added, box);
            Cv2.BitwiseOr(target, pixels, target);
            known.Add(box);
            count++;
        }

        // Morceaux sombres séparés du contour : lettres entières, puis ponctuation dans le prolongement d'une ligne.
        using (var labels = new Mat())
        {
            var pending = Components(dark, labels).Where(c =>
                c.Area >= 3 && c.Box.Height <= 1.4 * h && c.Box.Width <= 4 * h && allowed.IntersectsWith(c.Box)
                && !Covers(text, labels, c) && Surrounded(gray, dark, interior, labels, c, threshold)).ToList();
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var c in pending.ToList())
                {
                    var letter = c.Box.Height >= 0.6 * h && known.Any(k => Near(k, c.Box, 1.5 * h));
                    if (!letter && !known.Any(k => Follows(k, c.Box, h, 0.7 * h))) continue;
                    Add(labels, c.Label, c.Box);
                    pending.Remove(c);
                    changed = true;
                }
            }
        }

        // Lettre ou point qui touche vraiment le contour : l'encre des lettres est plus noire que le dessin et
        // leurs traits plus épais que le contour, qui disparaît à l'ouverture.
        using (var ink = gray.Threshold(InkLevel(gray, text, threshold), 255, ThresholdTypes.BinaryInv))
        using (var labels = new Mat())
        {
            Cv2.Subtract(ink, text, ink);
            Cv2.Subtract(ink, added, ink);
            var d = Math.Max(3, (int)Math.Round(h * 0.16));
            Cv2.MorphologyEx(ink, ink, MorphTypes.Open, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(d, d)));
            foreach (var c in Components(ink, labels).OrderBy(c => c.Box.X))
            {
                var dot = c.Box.Height <= 0.4 * h && c.Box.Width <= 0.4 * h && c.Area >= 0.55 * c.Box.Width * c.Box.Height;
                var letter = c.Box.Height >= 0.6 * h && c.Box.Height <= 1.3 * h && c.Box.Width <= 1.5 * h;
                if ((!dot && !letter) || !allowed.IntersectsWith(c.Box)) continue;
                if (!known.Any(k => Follows(k, c.Box, h, 0.5 * h)) || InteriorShare(interior, added, labels, c) < 0.5) continue;
                Add(labels, c.Label, c.Box);
            }
        }
        if (count == 0) return 0;

        // L'intérieur s'étend aux lettres retrouvées et aux blancs qui les séparent, jamais au contour.
        using var area = added.Dilate(Disc(3));
        Cv2.MorphologyEx(area, area, MorphTypes.Close, Disc(3));
        using var own = added.Dilate(Disc(1));
        Cv2.BitwiseOr(own, text, own);
        using var outline = new Mat();
        Cv2.Subtract(dark, own, outline);
        Cv2.Subtract(area, outline, area);
        Cv2.BitwiseOr(interior, area, interior);
        Cv2.BitwiseOr(text, added, text);
        return count;
    }

    private readonly record struct Component(int Label, Rect Box, int Area);

    private static List<Component> Components(Mat mask, Mat? labels)
    {
        using var own = labels is null ? new Mat() : null;
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(mask, labels ?? own!, stats, centroids, PixelConnectivity.Connectivity8);
        return Enumerable.Range(1, Math.Max(0, n - 1)).Select(l => new Component(l,
            new Rect(stats.At<int>(l, (int)ConnectedComponentsTypes.Left), stats.At<int>(l, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(l, (int)ConnectedComponentsTypes.Width), stats.At<int>(l, (int)ConnectedComponentsTypes.Height)),
            stats.At<int>(l, (int)ConnectedComponentsTypes.Area))).ToList();
    }

    private static Mat Disc(int radius) => Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * radius + 1, 2 * radius + 1));

    /// <summary>Le morceau est-il déjà, au moins en partie, dans le masque des lettres ?</summary>
    private static bool Covers(Mat text, Mat labels, Component c)
    {
        using var part = new Mat(labels, c.Box);
        using var pixels = new Mat();
        Cv2.Compare(part, Scalar.All(c.Label), pixels, CmpTypes.EQ);
        using var letters = new Mat(text, c.Box);
        Cv2.BitwiseAnd(pixels, letters, pixels);
        return Cv2.CountNonZero(pixels) > 0;
    }

    /// <summary>Pixels du morceau et anneau de 4 px autour de lui, dans le rectangle retourné.</summary>
    private static Rect Ring(Mat labels, Component c, Mat ring)
    {
        var box = c.Box;
        box.Inflate(5, 5);
        box &= new Rect(0, 0, labels.Width, labels.Height);
        using var part = new Mat(labels, box);
        using var pixels = new Mat();
        Cv2.Compare(part, Scalar.All(c.Label), pixels, CmpTypes.EQ);
        Cv2.Dilate(pixels, ring, Disc(4));
        Cv2.Subtract(ring, pixels, ring);
        return box;
    }

    /// <summary>Morceau posé sur le fond de la bulle : fond clair tout autour, en bonne partie dans l'intérieur connu.</summary>
    private static bool Surrounded(Mat gray, Mat dark, Mat interior, Mat labels, Component c, double threshold)
    {
        using var ring = new Mat();
        var box = Ring(labels, c, ring);
        var total = Cv2.CountNonZero(ring);
        if (total == 0) return false;
        using var inside = new Mat(interior, box);
        using var common = new Mat();
        Cv2.BitwiseAnd(ring, inside, common);
        if (Cv2.CountNonZero(common) < 0.3 * total) return false;
        using var strokes = new Mat(dark, box);
        Cv2.Subtract(ring, strokes, ring);
        using var level = new Mat(gray, box);
        return Cv2.CountNonZero(ring) >= 0.4 * total && Cv2.Mean(level, ring).Val0 >= threshold + 25;
    }

    /// <summary>Part (0-1) du tour du morceau qui est dans la bulle (intérieur connu ou lettres retrouvées).</summary>
    private static double InteriorShare(Mat interior, Mat added, Mat labels, Component c)
    {
        using var ring = new Mat();
        var box = Ring(labels, c, ring);
        var total = Cv2.CountNonZero(ring);
        if (total == 0) return 0;
        using var a = new Mat(interior, box);
        using var b = new Mat(added, box);
        using var near = b.Dilate(Disc(3));
        Cv2.BitwiseOr(near, a, near);
        Cv2.BitwiseAnd(near, ring, near);
        return Cv2.CountNonZero(near) / (double)total;
    }

    /// <summary>Niveau de gris qui sépare le noir des lettres connues du dessin, plus clair.</summary>
    private static double InkLevel(Mat gray, Mat text, double threshold)
    {
        using var core = text.Erode(Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)));
        var level = Cv2.Mean(gray, Cv2.CountNonZero(core) > 0 ? core : text).Val0;
        return Math.Min(threshold, level + 45);
    }

    private static bool Near(Rect a, Rect b, double distance) =>
        Math.Max(a.X, b.X) - Math.Min(a.Right, b.Right) <= distance && Math.Max(a.Y, b.Y) - Math.Min(a.Bottom, b.Bottom) <= distance;

    /// <summary><paramref name="part"/> est-il sur la même ligne que la lettre <paramref name="letter"/>, à côté d'elle ?</summary>
    private static bool Follows(Rect letter, Rect part, double h, double distance) =>
        letter.Height >= 0.6 * h
        && Math.Max(letter.X, part.X) - Math.Min(letter.Right, part.Right) <= distance
        && part.Y >= letter.Y - 0.25 * h && part.Bottom <= letter.Bottom + 0.3 * h;
}
