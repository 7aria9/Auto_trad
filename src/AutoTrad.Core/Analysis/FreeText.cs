using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Analysis;

/// <summary>Effet visuel d'un texte libre (titre, nom de technique…) mesuré sur l'image d'origine.</summary>
public sealed record TextEffect(
    Scalar TopColor,       // couleur de remplissage en haut des lettres (BGR)
    Scalar BottomColor,    // couleur de remplissage en bas (dégradé vertical)
    Scalar OutlineColor,   // couleur du contour des lettres
    double OutlineWidth,   // épaisseur du contour (px), 0 = aucun
    Scalar ShadowColor,    // halo/ombre autour du contour
    double ShadowWidth);   // largeur du halo (px), 0 = aucun

/// <summary>
/// Texte hors bulle (titre, narration, nom d'attaque) : les lettres sont souvent colorées, en dégradé,
/// avec un contour, sur un fond dessiné. On les isole en essayant plusieurs couches de couleur
/// (luminosité, rouge-vert, jaune-bleu, saturation, chacune en clair sur foncé ou l'inverse) et en
/// gardant celle qui donne des lettres.
/// </summary>
public static class FreeText
{
    /// <summary>
    /// Couches essayées : L/A/B (Lab), S/V (HSV) ; « + » = lettres claires, « - » = lettres foncées ;
    /// suffixe « a » = seuil local (adaptatif) : robuste quand le fond change d'une ligne à l'autre
    /// (titre orange en haut, jaune en bas, sur un dégradé).
    /// </summary>
    public static readonly string[] Channels =
        ["B+a", "B+", "B-a", "B-", "A+a", "A+", "A-a", "A-", "L-a", "L-", "L+a", "L+", "S+a", "S+", "S-a", "V-a", "V+a", "V+"];

    /// <summary>Masque binaire des lettres pour une couche (relatif au cadre).</summary>
    public static Mat LetterMask(Mat roi, string channel)
    {
        using var plane = Plane(roi, channel[0]);
        var bright = channel[1] == '+';
        using var bin = new Mat();
        if (channel.EndsWith('a'))
        {
            var block = Math.Max(31, Math.Min(plane.Rows, plane.Cols) / 3) | 1;
            Cv2.AdaptiveThreshold(plane, bin, 255, AdaptiveThresholdTypes.MeanC,
                bright ? ThresholdTypes.Binary : ThresholdTypes.BinaryInv, block, bright ? -12 : 12);
        }
        else
        {
            Cv2.Threshold(plane, bin, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
            if (!bright) Cv2.BitwiseNot(bin, bin);
        }
        return KeepLetters(bin, out _);
    }

    /// <summary>
    /// Note « ressemble à du texte » d'un masque, sans OCR : lettres nombreuses, de hauteurs proches, et d'une
    /// couleur différente du fond (sinon le masque a pris les morceaux de fond entre les lignes du dessin).
    /// </summary>
    public static double HeuristicScore(Mat roi, Mat mask)
    {
        return ShapeScore(roi, mask, BorderColor(roi));
    }

    /// <summary>
    /// Lettres = composantes compactes (ni filets ni bandes), de hauteurs proches, alignées par lignes d'au moins
    /// trois. La note baisse si le masque contient beaucoup d'autres pixels (fond, dessin).
    /// </summary>
    private static double ShapeScore(Mat roi, Mat mask, Scalar background)
    {
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids);

        // Couleur moyenne de chaque composante : un morceau de fond (même couleur que le pourtour) n'est pas une lettre.
        var sums = new double[n, 3];
        var li = labels.GetGenericIndexer<int>();
        var ri = roi.GetGenericIndexer<Vec3b>();
        for (var y = 0; y < labels.Rows; y++)
        for (var x = 0; x < labels.Cols; x++)
        {
            var l = li[y, x];
            if (l == 0) continue;
            var p = ri[y, x];
            sums[l, 0] += p.Item0; sums[l, 1] += p.Item1; sums[l, 2] += p.Item2;
        }

        var letters = new List<(double Cy, int H, int Area)>();
        var total = 0;
        for (var i = 1; i < n; i++)
        {
            var w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            var h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            var a = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            total += a;
            if (h < 8) continue;
            var ratio = w / (double)h;
            var fill = a / (double)(w * h);
            if (ratio is < 0.15 or > 3 || fill is < 0.2 or > 0.92) continue;
            double db = sums[i, 0] / a - background.Val0, dg = sums[i, 1] / a - background.Val1, dr = sums[i, 2] / a - background.Val2;
            if (Math.Sqrt(db * db + dg * dg + dr * dr) < 40) continue;
            letters.Add((stats.At<int>(i, (int)ConnectedComponentsTypes.Top) + h / 2.0, h, a));
        }
        if (letters.Count < 3 || total == 0) return 0;
        var median = letters.Select(l => l.H).Order().ElementAt(letters.Count / 2);
        var similar = letters.Where(l => Math.Abs(l.H - median) < 0.4 * median).ToList();
        // Alignées : au moins deux autres lettres sur la même ligne.
        var aligned = similar.Where(l => similar.Count(o => Math.Abs(o.Cy - l.Cy) < 0.35 * median) >= 3).ToList();
        if (aligned.Count == 0) return 0;
        var purity = aligned.Sum(l => l.Area) / (double)total;
        return aligned.Count * purity * purity;
    }

    /// <summary>
    /// Choisit la meilleure couche. <paramref name="ocrScore"/> (optionnel) lit le masque et note la lecture :
    /// c'est le critère le plus sûr ; sinon on se contente de la forme des composantes.
    /// </summary>
    public static (string Channel, Mat Mask) BestMask(Mat roi, Func<Mat, double>? ocrScore = null)
    {
        string best = Channels[0];
        Mat? bestMask = null;
        var bestScore = double.MinValue;
        foreach (var channel in Channels)
        {
            var mask = LetterMask(roi, channel);
            var score = HeuristicScore(roi, mask);
            var fraction = Cv2.CountNonZero(mask) / (double)(mask.Rows * mask.Cols);
            if (ocrScore is not null && fraction is > 0.01 and < 0.5) score = ocrScore(mask) + score * 0.01;
            if (score > bestScore)
            {
                bestMask?.Dispose();
                bestMask = mask; best = channel; bestScore = score;
            }
            else mask.Dispose();
        }
        return (best, bestMask!);
    }

    /// <summary>Mesure le dégradé, le contour et le halo autour des lettres.</summary>
    public static TextEffect MeasureEffect(Mat roi, Mat mask)
    {
        var rect = Cv2.BoundingRect(mask);
        if (rect.Width == 0) return new TextEffect(Scalar.All(0), Scalar.All(0), Scalar.All(255), 0, Scalar.All(0), 0);

        // Dégradé : couleur médiane du quart haut et du quart bas des lettres (érodées, pour éviter le contour).
        using var core = mask.Erode(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(5, 5)));
        var fillMask = Cv2.CountNonZero(core) > 50 ? core : mask;
        var top = MedianColor(roi, fillMask, new Rect(rect.X, rect.Y, rect.Width, Math.Max(1, rect.Height / 4)));
        var bottom = MedianColor(roi, fillMask, new Rect(rect.X, rect.Bottom - Math.Max(1, rect.Height / 4), rect.Width, Math.Max(1, rect.Height / 4)));

        // Contour : anneaux successifs autour des lettres, tant qu'ils sont nettement plus foncés que le fond lointain.
        using var far = Ring(mask, 18, 26);
        var farLevel = MeanLuma(roi, far);
        var fillLevel = Luma(MedianColor(roi, fillMask, rect));
        var width = 0;
        var outlineColor = Scalar.All(0);
        for (var r = 1; r <= 12; r++)
        {
            using var ring = Ring(mask, r - 1, r);
            var level = MeanLuma(roi, ring);
            if (level > Math.Min(farLevel, fillLevel) - 25) break;
            width = r;
            if (r <= 3) outlineColor = MedianColor(roi, ring, new Rect(0, 0, roi.Width, roi.Height));
        }
        if (width > 0)
        {
            using var whole = Ring(mask, 0, width);
            outlineColor = DarkestHalf(roi, whole);
        }

        // Halo : au-delà du contour, une zone plus foncée que le fond lointain (ombre douce).
        var shadowWidth = 0;
        var shadowColor = Scalar.All(0);
        for (var r = width + 2; r <= width + 14; r += 2)
        {
            using var ring = Ring(mask, r - 2, r);
            if (MeanLuma(roi, ring) > farLevel - 12) break;
            shadowWidth = r - width;
        }
        if (shadowWidth > 0)
        {
            using var halo = Ring(mask, width, width + shadowWidth);
            shadowColor = MedianColor(roi, halo, new Rect(0, 0, roi.Width, roi.Height));
        }
        return new TextEffect(top, bottom, outlineColor, width, shadowColor, shadowWidth);
    }

    /// <summary>Masque à effacer : lettres + contour + halo.</summary>
    public static Mat EraseMask(Mat mask, TextEffect effect)
    {
        var grow = (int)Math.Ceiling(effect.OutlineWidth + effect.ShadowWidth) + 3;
        return mask.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * grow + 1, 2 * grow + 1)));
    }

    /// <summary>Hauteur typique des lettres du masque (px).</summary>
    public static double LetterHeight(Mat mask, out int count)
    {
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids);
        var heights = new List<int>();
        for (var i = 1; i < n; i++)
        {
            var h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            if (h >= 6) heights.Add(h);
        }
        count = heights.Count;
        if (heights.Count == 0) return 0;
        // Les petits morceaux (apostrophes, points, bouts de dessin) ne comptent pas.
        var max = heights.Max();
        var letters = heights.Where(h => h >= 0.45 * max).Order().ToList();
        return letters[letters.Count / 2];
    }

    // ---------- outils ----------

    private static Mat Plane(Mat roi, char c)
    {
        var code = c is 'S' or 'V' ? ColorConversionCodes.BGR2HSV : ColorConversionCodes.BGR2Lab;
        using var converted = roi.CvtColor(code);
        var index = c switch { 'L' => 0, 'A' => 1, 'B' => 2, 'S' => 1, 'V' => 2, _ => 0 };
        return converted.ExtractChannel(index);
    }

    /// <summary>Garde les composantes de taille « lettre » qui ne touchent pas le bord du cadre.</summary>
    private static Mat KeepLetters(Mat bin, out int count)
    {
        var keep = new Mat(bin.Size(), MatType.CV_8UC1, Scalar.All(0));
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(bin, labels, stats, centroids);
        var ok = new bool[n];
        count = 0;
        for (var i = 1; i < n; i++)
        {
            var x = stats.At<int>(i, (int)ConnectedComponentsTypes.Left);
            var y = stats.At<int>(i, (int)ConnectedComponentsTypes.Top);
            var w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
            var h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            var a = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            if (a < 15 || h < 5) continue;
            var sides = (x == 0 ? 1 : 0) + (y == 0 ? 1 : 0) + (x + w >= bin.Cols ? 1 : 0) + (y + h >= bin.Rows ? 1 : 0);
            // Touche le bord : fond ou trait qui traverse, sauf une lettre simplement coupée par un cadre un peu juste.
            if (sides >= 2 || (sides == 1 && (w > bin.Cols * 0.5 || h > bin.Rows * 0.5))) continue;
            if (h > bin.Rows * 0.9 || (w > bin.Cols * 0.6 && h > bin.Rows * 0.5)) continue;
            if (a < 0.12 * w * h) continue;                                           // trait fin (lignes de vitesse)
            ok[i] = true; count++;
        }
        var li = labels.GetGenericIndexer<int>();
        var ki = keep.GetGenericIndexer<byte>();
        for (var y = 0; y < labels.Rows; y++)
        for (var x = 0; x < labels.Cols; x++)
            if (ok[li[y, x]]) ki[y, x] = 255;
        return keep;
    }

    /// <summary>Couleur médiane d'une bande de 4 px sur le pourtour du cadre : le fond.</summary>
    private static Scalar BorderColor(Mat roi)
    {
        using var band = new Mat(roi.Size(), MatType.CV_8UC1, Scalar.All(255));
        var inner = new Rect(4, 4, Math.Max(0, roi.Width - 8), Math.Max(0, roi.Height - 8));
        if (inner.Width > 0 && inner.Height > 0) band[inner].SetTo(Scalar.All(0));
        return MedianColor(roi, band, new Rect(0, 0, roi.Width, roi.Height));
    }

    private static Mat Ring(Mat mask, int inner, int outer)
    {
        using var a = inner <= 0 ? mask.Clone() : mask.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * inner + 1, 2 * inner + 1)));
        using var b = mask.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * outer + 1, 2 * outer + 1)));
        var ring = new Mat();
        Cv2.Subtract(b, a, ring);
        return ring;
    }

    private static double Luma(Scalar bgr) => 0.114 * bgr.Val0 + 0.587 * bgr.Val1 + 0.299 * bgr.Val2;

    private static double MeanLuma(Mat roi, Mat mask) =>
        Cv2.CountNonZero(mask) == 0 ? 255 : Luma(Cv2.Mean(roi, mask));

    internal static Scalar MedianColor(Mat roi, Mat mask, Rect area)
    {
        area = area.Intersect(new Rect(0, 0, roi.Width, roi.Height));
        var b = new List<byte>(); var g = new List<byte>(); var r = new List<byte>();
        var mi = mask.GetGenericIndexer<byte>();
        var ri = roi.GetGenericIndexer<Vec3b>();
        for (var y = area.Top; y < area.Bottom; y++)
        for (var x = area.Left; x < area.Right; x++)
        {
            if (mi[y, x] == 0) continue;
            var p = ri[y, x];
            b.Add(p.Item0); g.Add(p.Item1); r.Add(p.Item2);
        }
        if (b.Count == 0) return Scalar.All(0);
        b.Sort(); g.Sort(); r.Sort();
        return new Scalar(b[b.Count / 2], g[g.Count / 2], r[r.Count / 2]);
    }

    private static Scalar DarkestHalf(Mat roi, Mat mask)
    {
        var pixels = new List<Vec3b>();
        var mi = mask.GetGenericIndexer<byte>();
        var ri = roi.GetGenericIndexer<Vec3b>();
        for (var y = 0; y < roi.Rows; y++)
        for (var x = 0; x < roi.Cols; x++)
            if (mi[y, x] != 0) pixels.Add(ri[y, x]);
        if (pixels.Count == 0) return Scalar.All(0);
        var dark = pixels.OrderBy(p => p.Item0 * 0.114 + p.Item1 * 0.587 + p.Item2 * 0.299).Take(Math.Max(1, pixels.Count / 2)).ToList();
        var mid = dark[dark.Count / 2];
        return new Scalar(mid.Item0, mid.Item1, mid.Item2);
    }

    /// <summary>Cadre d'analyse d'un texte libre : un peu plus large que le cadre tracé, pour ne pas couper les lettres.</summary>
    public static Box AnalysisBox(Box box, int imageWidth, int imageHeight)
    {
        var dx = Math.Max(6, box.Width / 16);
        var dy = Math.Max(6, box.Height / 16);
        return box.Inflate(dx, dy).Clamp(imageWidth, imageHeight);
    }

    /// <summary>Le cadre ressemble-t-il à une bulle (intérieur clair et uni) plutôt qu'à du texte sur le dessin ?</summary>
    public static bool LooksLikeBubble(Mat image, Box box)
    {
        var b = box.Clamp(image.Width, image.Height);
        if (b.Width < 4 || b.Height < 4) return true;
        using var shape = BubbleShape.Analyze(image, b);
        return LooksLikeBubble(image, shape);
    }

    /// <summary>Même question pour une forme déjà analysée sur <paramref name="image"/>.</summary>
    /// <param name="minLevel">Clarté minimale du fond (0-255).</param>
    internal static bool LooksLikeBubble(Mat image, BubbleShape shape, double minLevel = 215)
    {
        if (shape.IsSpikyOval) return true; // reconnue à son bord hérissé : son fond, à demi transparent, n'est ni clair ni uni
        var interior = Cv2.CountNonZero(shape.Interior) / (double)(shape.Bounds.Width * shape.Bounds.Height);
        var level = Luma(shape.Background);
        if (level < minLevel || interior < 0.3) return false;
        // Bulle un peu transparente à cheval sur deux fonds : deux zones unies de clartés différentes.
        return shape.UniformBackground || FlatBackground(image, shape);
    }

    /// <summary>
    /// Fond de l'intérieur fait de zones unies (pas de dessin) : presque aucun pixel du fond, hors lettres,
    /// n'a de variation locale marquée, même si sa clarté change d'une zone à l'autre. Les traits pâles du dessin
    /// vus à travers une bulle un peu transparente (bord de porte, de case) restent sous le seuil.
    /// </summary>
    private static bool FlatBackground(Mat image, BubbleShape shape)
    {
        var b = shape.Bounds;
        using var roi = new Mat(image, new Rect(b.X, b.Y, b.Width, b.Height));
        using var gray = roi.Channels() == 1 ? roi.Clone() : roi.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var gx = gray.Sobel(MatType.CV_32F, 1, 0);
        using var gy = gray.Sobel(MatType.CV_32F, 0, 1);
        using var magnitude = new Mat();
        Cv2.Magnitude(gx, gy, magnitude);
        using var busy = magnitude.Threshold(100, 255, ThresholdTypes.Binary); // marche de clarté de 25 environ
        using var busy8 = new Mat();
        busy.ConvertTo(busy8, MatType.CV_8UC1);

        using var background = shape.Interior.Erode(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(9, 9)));
        // Lettres et autres traits sombres (lettres hors du cadre tracé, contour) : pas du fond.
        using (var strokes = gray.Threshold(Math.Max(40, Luma(shape.Background) - 70), 255, ThresholdTypes.BinaryInv))
        using (var letters = new Mat())
        using (var notLetters = new Mat())
        {
            Cv2.BitwiseOr(strokes, shape.TextMask, letters);
            Cv2.Dilate(letters, letters, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(9, 9)));
            Cv2.BitwiseNot(letters, notLetters);
            Cv2.BitwiseAnd(background, notLetters, background);
        }
        var total = Cv2.CountNonZero(background);
        if (total == 0) return false;
        Cv2.BitwiseAnd(busy8, background, busy8);
        return Cv2.CountNonZero(busy8) <= total * 0.05;
    }
}
