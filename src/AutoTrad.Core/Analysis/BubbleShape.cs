using AutoTrad.Core.Detection;
using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Analysis;

/// <summary>
/// Forme réelle d'une bulle, calculée sur l'image d'origine à partir de son rectangle :
/// - <see cref="Interior"/> : l'intérieur clair de la bulle (sans le contour ni le dessin autour) ;
/// - <see cref="TextMask"/> : uniquement les lettres (les morceaux de contour sont exclus) ;
/// - largeur disponible ligne par ligne, pour que le texte suive la forme ovale.
/// Tous les masques sont relatifs au rectangle <see cref="Bounds"/>.
/// </summary>
public sealed class BubbleShape : IDisposable
{
    public Box Bounds { get; }
    public Mat Interior { get; }
    public Mat TextMask { get; }
    /// <summary>Couleur du fond de la bulle (BGR).</summary>
    public Scalar Background { get; }
    /// <summary>Le fond est-il uni (alors on repeint simplement les lettres) ?</summary>
    public bool UniformBackground { get; }
    /// <summary>Hauteur typique d'une lettre du texte d'origine (px), 0 si inconnue.</summary>
    public double LetterHeight { get; }
    /// <summary>Nombre de lettres (composantes) détectées : 0 = bulle sans texte.</summary>
    public int LetterCount { get; private set; }
    /// <summary>Texte libre (hors bulle) : effet mesuré sur les lettres d'origine, sinon null.</summary>
    public TextEffect? Effect { get; private init; }
    /// <summary>Zone à effacer (relative au cadre) ; null = les lettres seules, dans l'intérieur de la bulle.</summary>
    public Mat? EraseMask { get; private init; }
    public bool IsFreeText => Effect is not null;
    /// <summary>Bulle à demi transparente au bord hérissé, trouvée par <see cref="SpikyOval"/> : le dessin se voit au travers.</summary>
    public bool IsSpikyOval { get; private init; }

    private readonly int _safeMargin;
    private readonly int[] _left;
    private readonly int[] _right;

    private BubbleShape(Box bounds, Mat interior, Mat textMask, Scalar background, bool uniform, double letterHeight, int letterCount, int safeMargin)
    {
        Bounds = bounds;
        Interior = interior;
        TextMask = textMask;
        Background = background;
        UniformBackground = uniform;
        LetterHeight = letterHeight;
        LetterCount = letterCount;

        _safeMargin = safeMargin;
        _left = new int[interior.Rows];
        _right = new int[interior.Rows];
        MeasureWritableRows(interior);
    }

    /// <summary>Zone sûre pour écrire : <paramref name="area"/> rétrécie d'une marge, mesurée ligne par ligne.</summary>
    /// <param name="own">Part de la zone réservée à cette bulle (doubles bulles), null = toute la zone.</param>
    private void MeasureWritableRows(Mat area, Mat? own = null)
    {
        using var safe = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * _safeMargin + 1, 2 * _safeMargin + 1));
        Cv2.Erode(area, safe, kernel, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
        if (own is not null)
        {
            // Côté voisin il n'y a pas de contour à éviter : juste de quoi séparer nettement les deux textes.
            var gap = 2 * Math.Max(2, (int)Math.Round(LetterHeight * 0.4)) + 1;
            using var apart = own.Erode(Cv2.GetStructuringElement(MorphShapes.Rect, new Size(gap, gap)));
            Cv2.BitwiseAnd(safe, apart, safe);
        }
        var idx = safe.GetGenericIndexer<byte>();
        for (var y = 0; y < safe.Rows; y++)
        {
            _left[y] = -1; _right[y] = -1;
            for (var x = 0; x < safe.Cols; x++) if (idx[y, x] != 0) { _left[y] = x; break; }
            for (var x = safe.Cols - 1; x >= 0; x--) if (idx[y, x] != 0) { _right[y] = x; break; }
        }
    }

    /// <summary>
    /// Doubles bulles soudées : l'intérieur se prolonge dans la bulle voisine. Réserve à chacune son côté, pour que
    /// les deux traductions ne se touchent pas. La limite est la ligne où les ovales inscrits dans les deux cadres se
    /// croisent. Sans effet si les intérieurs sont séparés par un trait.
    /// </summary>
    public void KeepOwnSide(Box own, IEnumerable<Box> neighbours)
    {
        // Presque le même cadre : doublon, pas une bulle voisine.
        var others = neighbours.Where(o => o.Area > 0 && Overlaps(o, own) && o.IoU(own) < 0.5).ToList();
        if (others.Count == 0 || own.Area == 0) return;
        using var area = Interior.Clone();
        var ai = area.GetGenericIndexer<byte>();
        var changed = false;
        foreach (var other in others)
        {
            var theirs = new List<(int X, int Y)>();
            int beyond = 0, total = 0;
            for (var y = 0; y < area.Rows; y++)
            for (var x = 0; x < area.Cols; x++)
            {
                if (ai[y, x] == 0) continue;
                total++;
                var mine = OvalDistance(own, Bounds.X + x, Bounds.Y + y);
                var their = OvalDistance(other, Bounds.X + x, Bounds.Y + y);
                if (their >= mine) continue;
                theirs.Add((x, y));
                if (mine > 1.05 && their < 1) beyond++;
            }
            if (beyond < 0.02 * total) continue; // l'intérieur s'arrête à la voisine : deux bulles séparées
            foreach (var (x, y) in theirs) ai[y, x] = 0;
            changed = true;
        }
        if (changed) MeasureWritableRows(Interior, area);
    }

    /// <summary>Distance (au carré) au centre de l'ovale inscrit dans le cadre ; 1 = sur l'ovale.</summary>
    private static double OvalDistance(Box box, int x, int y)
    {
        var dx = (x - box.X - box.Width / 2.0) / (box.Width / 2.0);
        var dy = (y - box.Y - box.Height / 2.0) / (box.Height / 2.0);
        return dx * dx + dy * dy;
    }

    /// <summary>Plage horizontale commune (coordonnées image) à toutes les lignes de y0 à y1, ou null si une ligne est vide.</summary>
    public (float Left, float Right)? HorizontalSpan(float y0, float y1)
    {
        var top = (int)Math.Floor(y0) - Bounds.Y;
        var bottom = (int)Math.Ceiling(y1) - Bounds.Y;
        if (top < 0 || bottom >= _left.Length) return null;
        int left = int.MinValue, right = int.MaxValue;
        for (var y = top; y <= bottom; y++)
        {
            if (_left[y] < 0) return null;
            left = Math.Max(left, _left[y]);
            right = Math.Min(right, _right[y]);
        }
        return right <= left ? null : (Bounds.X + left, Bounds.X + right);
    }

    /// <summary>Haut, bas et centre vertical de la zone où l'on peut écrire (coordonnées image).</summary>
    /// <remarks>
    /// Si la zone est en plusieurs morceaux (bande vide entre deux), seul le plus grand compte : sinon le
    /// centre tombe entre les morceaux, au bord de la vraie bulle, et le texte n'y tient qu'en tout petit.
    /// </remarks>
    public (float Top, float Bottom, float CenterY) VerticalExtent()
    {
        int top = -1, bottom = -1;
        double sum = 0, weight = 0;
        int runTop = -1;
        double runSum = 0, runWeight = 0;
        for (var y = 0; y <= _left.Length; y++)
        {
            if (y < _left.Length && _left[y] >= 0)
            {
                if (runTop < 0) { runTop = y; runSum = 0; runWeight = 0; }
                var w = _right[y] - _left[y] + 1;
                runSum += y * (double)w; runWeight += w;
                continue;
            }
            if (runTop >= 0 && runWeight > weight)
            {
                top = runTop; bottom = y - 1; sum = runSum; weight = runWeight;
            }
            runTop = -1;
        }
        if (top < 0) return (Bounds.Y, Bounds.Bottom, Bounds.Y + Bounds.Height / 2f);
        return (Bounds.Y + top, Bounds.Y + bottom, Bounds.Y + (float)(sum / weight));
    }

    /// <summary>
    /// Texte libre (titre, narration sur le dessin) : pas d'intérieur de bulle, tout le cadre est utilisable.
    /// <paramref name="channel"/> = couche de couleur qui isole les lettres (voir <see cref="FreeText"/>) ;
    /// null = choisie automatiquement.
    /// </summary>
    public static BubbleShape AnalyzeFree(Mat image, Box box, string? channel)
    {
        var b = FreeText.AnalysisBox(box, image.Width, image.Height);
        using var roi = new Mat(image, new Rect(b.X, b.Y, Math.Max(1, b.Width), Math.Max(1, b.Height)));
        var mask = channel is null ? FreeText.BestMask(roi).Mask : FreeText.LetterMask(roi, channel);
        if (channel is not null && FreeText.LetterHeight(mask, out _) == 0)
        {
            // La couche choisie à la lecture ne trouve plus de lettres (cadre retouché depuis, par exemple) :
            // sans repli, rien ne serait effacé et la traduction serait posée par-dessus le texte d'origine.
            mask.Dispose();
            mask = FreeText.BestMask(roi).Mask;
        }
        var effect = FreeText.MeasureEffect(roi, mask);
        var letterHeight = FreeText.LetterHeight(mask, out var count);
        var interior = new Mat(mask.Size(), MatType.CV_8UC1, Scalar.All(255));
        var margin = Math.Max(2, (int)(Math.Min(b.Width, b.Height) * 0.03));
        return new BubbleShape(b, interior, mask, Scalar.All(255), false, letterHeight, count, margin)
        {
            Effect = effect,
            EraseMask = FreeText.EraseMask(mask, effect),
        };
    }

    /// <summary>
    /// Analyse une bulle à partir de son cadre. Si le cadre ne contient qu'une partie de la bulle (cadre tracé
    /// autour du texte seulement), l'intérieur clair « fuit » par les bords du cadre : on refait alors l'analyse
    /// sur un cadre agrandi, pour retrouver la bulle et des lettres entières (sinon les lettres qui touchent
    /// le bord, ou toutes si le cadre colle au texte, ne sont pas effacées).
    /// </summary>
    public static BubbleShape Analyze(Mat image, Box box, int safeMargin = -1)
    {
        var frame = box.Clamp(image.Width, image.Height);
        // Bulle rectangulaire : le texte y arrive souvent à un ou deux pixels du bord, et la recherche générale de
        // l'intérieur perdrait la ligne qui le touche.
        if (RectangleFinder.InteriorOf(image, frame) is { } rectangle)
            return AnalyzeIn(image, rectangle.Area, null, safeMargin, out _, rectangle.Interior);
        if (AnalyzeSpiky(image, frame, safeMargin) is { } spiky) return spiky;

        var shape = AnalyzeIn(image, frame, null, safeMargin, out var leaked);
        if (!leaked || frame.Width < 4 || frame.Height < 4) return shape;

        var grown = frame.Inflate(Math.Max(16, frame.Width / 4), Math.Max(16, frame.Height / 2)).Clamp(image.Width, image.Height);
        if (grown == frame) return shape;
        var wide = AnalyzeIn(image, grown, new Rect(frame.X - grown.X, frame.Y - grown.Y, frame.Width, frame.Height), safeMargin, out _);
        if (wide.LetterCount < shape.LetterCount) { wide.Dispose(); return shape; }
        shape.Dispose();
        return wide;
    }

    /// <summary>
    /// Bulle à demi transparente au bord hérissé que désigne <paramref name="frame"/>, ou null. L'intérieur est l'ovale
    /// entier ; les lettres y sont séparées du dessin, qui n'est jamais aussi sombre à travers le voile clair.
    /// </summary>
    private static BubbleShape? AnalyzeSpiky(Mat image, Box frame, int safeMargin)
    {
        if (SpikyOval.Find(image, frame) is not { } oval) return null;
        var b = oval.Bounds.Inflate(2, 2).Clamp(image.Width, image.Height);
        using var roi = new Mat(image, new Rect(b.X, b.Y, b.Width, b.Height));
        using var gray = roi.Channels() == 1 ? roi.Clone() : roi.CvtColor(ColorConversionCodes.BGR2GRAY);
        var interior = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
        interior.Ellipse(new RotatedRect(new Point2f((float)(oval.Cx - b.X), (float)(oval.Cy - b.Y)),
            new Size2f((float)(2 * oval.A), (float)(2 * oval.B)), 0), Scalar.All(255), -1);

        // Seuil des lettres : à mi-chemin entre leur noir et la clarté du fond, sans prendre le dessin vu au travers.
        using var core = interior.Erode(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(9, 9)),
            borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
        core.GetArray(out byte[] inside);
        gray.GetArray(out byte[] levels);
        var values = levels.Where((_, i) => inside[i] != 0).Order().ToArray();
        if (values.Length < 100) { interior.Dispose(); return null; }
        double ink = values[values.Length / 50], paper = values[values.Length / 2];
        var text = FindText(gray, interior, ink + 0.5 * (paper - ink) + 70, null, false, out var letterHeight, out var letterCount);
        if (paper - ink < 60 || letterCount < 2)
        {
            interior.Dispose(); text.Dispose();
            return null;
        }

        // Les lettres portent souvent un liseré clair : il s'efface avec elles, sinon leur silhouette resterait.
        var halo = HaloWidth(gray, text, letterHeight) + 3;
        var erase = text.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * halo + 1, 2 * halo + 1)));
        using var background = new Mat();
        Cv2.Subtract(interior, erase, background);
        var mean = Cv2.CountNonZero(background) > 0 ? Cv2.Mean(roi, background) : Scalar.All(255);
        if (safeMargin < 0) safeMargin = Math.Max(5, (int)(Math.Min(b.Width, b.Height) * 0.08));
        // Jamais « uni » : une couleur unique ferait des taches sur le dessin vu au travers.
        var shape = new BubbleShape(b, interior, text, mean, false, letterHeight, letterCount, safeMargin) { EraseMask = erase, IsSpikyOval = true };
        if (shape.InteriorShare(frame) >= 0.3) return shape;
        shape.Dispose();
        return null;
    }

    /// <summary>Largeur (px) du liseré clair autour des lettres, 0 s'il n'y en a pas.</summary>
    private static int HaloWidth(Mat gray, Mat text, double letterHeight)
    {
        var max = Math.Clamp((int)Math.Round(letterHeight * 0.4), 3, 14);
        double Level(int from, int to)
        {
            using var a = text.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * from + 1, 2 * from + 1)));
            using var b = text.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * to + 1, 2 * to + 1)));
            Cv2.Subtract(b, a, b);
            return Cv2.CountNonZero(b) == 0 ? 0 : Cv2.Mean(gray, b).Val0;
        }
        var far = Level(max, max + 4);
        var width = 0;
        for (var r = 1; r <= max; r++)
            if (Level(r - 1, r) > far + 6) width = r;
        return width;
    }

    /// <summary>
    /// Bulle entière que désigne <paramref name="frame"/>, même tracé grossièrement (autour du texte seul, ou sur une
    /// partie de la bulle) : le cadre est agrandi peu à peu jusqu'à ce que l'intérieur soit fermé de tous côtés.
    /// Toutes les lettres de la bulle sont gardées. Null si le cadre ne désigne pas une zone fermée contenant du texte.
    /// </summary>
    internal static BubbleShape? AnalyzeClosed(Mat image, Box frame)
    {
        frame = frame.Clamp(image.Width, image.Height);
        if (frame.Width < 8 || frame.Height < 8) return null;
        if (AnalyzeSpiky(image, frame, -1) is { } spiky) return spiky;
        Box? previous = null;
        foreach (var growth in new[] { 0, 0.15, 0.35, 0.7, 1.2, 1.8, 2.6 })
        {
            var margin = growth == 0 ? 0 : 8;
            var b = frame.Inflate(margin + (int)(frame.Width * growth), margin + (int)(frame.Height * growth)).Clamp(image.Width, image.Height);
            if (b == previous) break; // toute l'image est déjà couverte
            previous = b;
            var leaked = false;
            var shape = RectangleFinder.InteriorOf(image, b) is { } rectangle
                ? AnalyzeIn(image, rectangle.Area, null, -1, out _, rectangle.Interior)
                : AnalyzeIn(image, b, null, -1, out leaked);
            var area = shape.Bounds;
            var edges = new PageEdges(area.X <= 0, area.Y <= 0, area.Right >= image.Width, area.Bottom >= image.Height);
            if (!leaked && shape.LetterCount >= 2 && TouchesBorder(shape.Interior, edges) <= 0.01
                && shape.InteriorShare(frame) >= 0.12)
            {
                // Zone trouvée dans un cadre bien plus grand qu'elle : analyse refaite au plus près, plus précise.
                var r = Cv2.BoundingRect(shape.Interior);
                var tight = new Box(area.X + r.X, area.Y + r.Y, r.Width, r.Height).Inflate(4, 4).Clamp(image.Width, image.Height);
                if (tight.Area > 0.8 * area.Area) return shape;
                var close = AnalyzeIn(image, tight, null, -1, out var lost);
                var (kept, spare) = !lost && close.LetterCount >= shape.LetterCount ? (close, shape) : (shape, close);
                spare.Dispose();
                return kept;
            }
            shape.Dispose();
        }
        return null;
    }

    /// <summary>Part (0-1) de <paramref name="frame"/> couverte par l'intérieur de la bulle.</summary>
    private double InteriorShare(Box frame)
    {
        var x = Math.Max(frame.X, Bounds.X); var y = Math.Max(frame.Y, Bounds.Y);
        var w = Math.Min(frame.Right, Bounds.Right) - x; var h = Math.Min(frame.Bottom, Bounds.Bottom) - y;
        if (w <= 0 || h <= 0) return 0;
        using var common = new Mat(Interior, new Rect(x - Bounds.X, y - Bounds.Y, w, h));
        return Cv2.CountNonZero(common) / (double)frame.Area;
    }

    /// <summary>
    /// Bulles qui se chevauchent : le rectangle d'une bulle contient souvent un coin de sa voisine, avec la fin
    /// (ou le début) de son texte ; quand les deux intérieurs se rejoignent, ces lettres entrent dans le masque.
    /// Retire du masque les lignes de texte qui appartiennent nettement plus à un cadre voisin qu'au cadre
    /// <paramref name="own"/> (en part de la ligne contenue dans chaque cadre). Une ligne que les deux cadres
    /// contiennent autant va à la bulle dont elle est nettement le plus près du centre ; sans indice, elle est gardée :
    /// on ne prend pas le risque de vider une bulle.
    /// </summary>
    /// <returns>Le nombre de lignes retirées.</returns>
    public int ExcludeNeighbours(Box own, IEnumerable<Box> neighbours)
    {
        var others = neighbours.Where(n => n != own && n.Area > 0 && Overlaps(n, Bounds)).ToList();
        if (others.Count == 0 || LetterCount == 0) return 0;

        // Lignes (ou morceaux de ligne) : lettres rapprochées horizontalement.
        var gap = Math.Max(5, (int)Math.Round(LetterHeight > 0 ? LetterHeight : 12));
        using var lines = TextMask.Dilate(Cv2.GetStructuringElement(MorphShapes.Rect, new Size(gap, 3)));
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(lines, labels, stats, centroids, PixelConnectivity.Connectivity8);
        var drop = new bool[n];
        var removed = 0;
        for (var l = 1; l < n; l++)
        {
            var line = new Box(Bounds.X + stats.At<int>(l, (int)ConnectedComponentsTypes.Left),
                               Bounds.Y + stats.At<int>(l, (int)ConnectedComponentsTypes.Top),
                               stats.At<int>(l, (int)ConnectedComponentsTypes.Width),
                               stats.At<int>(l, (int)ConnectedComponentsTypes.Height));
            var mine = Containment(line, own);
            var theirs = others.Max(o => Containment(line, o));
            if (theirs >= mine + 0.2 || (theirs > mine - 0.2 && InsideNeighbour(line, own, others))) { drop[l] = true; removed++; }
        }
        if (removed == 0) return 0;

        var li = labels.GetGenericIndexer<int>();
        var ti = TextMask.GetGenericIndexer<byte>();
        for (var y = 0; y < TextMask.Rows; y++)
        for (var x = 0; x < TextMask.Cols; x++)
            if (ti[y, x] != 0 && drop[li[y, x]]) ti[y, x] = 0;
        using (var letters = new Mat()) LetterCount = Math.Max(0, Cv2.ConnectedComponents(TextMask, letters, PixelConnectivity.Connectivity8) - 1);
        return removed;
    }

    /// <summary>
    /// Ligne contenue autant dans les deux cadres (coin commun de deux bulles soudées) : elle est à la voisine si son
    /// milieu est nettement plus près du centre de l'ovale voisin. Les cadres imbriqués ou presque identiques n'ont pas
    /// de côté net et ne comptent pas.
    /// </summary>
    private static bool InsideNeighbour(Box line, Box own, List<Box> others)
    {
        int x = line.X + line.Width / 2, y = line.Y + line.Height / 2;
        var mine = OvalDistance(own, x, y);
        return others.Any(o => o.IoU(own) < 0.5 && Containment(o, own) < 0.9 && Containment(own, o) < 0.9
            && Containment(line, o) > 0.5 && OvalDistance(o, x, y) < mine - 0.2);
    }

    private static bool Overlaps(Box a, Box b) =>
        a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    /// <summary>Part (0-1) de la surface de <paramref name="part"/> contenue dans <paramref name="box"/>.</summary>
    internal static double Containment(Box part, Box box)
    {
        var w = Math.Min(part.Right, box.Right) - Math.Max(part.X, box.X);
        var h = Math.Min(part.Bottom, box.Bottom) - Math.Max(part.Y, box.Y);
        return w <= 0 || h <= 0 || part.Area == 0 ? 0 : (double)w * h / part.Area;
    }

    /// <param name="frame">Cadre tracé, dans le repère de <paramref name="b"/>, quand l'analyse se fait sur un cadre
    /// agrandi : seules les lettres qui le touchent sont gardées (pas le texte d'une bulle voisine).</param>
    /// <param name="knownInterior">Intérieur déjà connu (bulle rectangulaire), sinon null ; la forme en devient propriétaire.</param>
    private static BubbleShape AnalyzeIn(Mat image, Box b, Rect? frame, int safeMargin, out bool leaked,
        Mat? knownInterior = null)
    {
        using var roi = new Mat(image, new Rect(b.X, b.Y, Math.Max(1, b.Width), Math.Max(1, b.Height)));
        using var gray = roi.Channels() == 1 ? roi.Clone() : roi.CvtColor(ColorConversionCodes.BGR2GRAY);

        // Côtés du cadre posés sur le bord de l'image : une bulle coupée par le bord de la page y touche
        // sans pour autant fuir (il n'y a rien au-delà).
        var pageEdges = new PageEdges(b.X <= 0, b.Y <= 0, b.Right >= image.Width, b.Bottom >= image.Height);
        leaked = false;
        var backgroundLevel = BackgroundLevel(gray);
        var interior = knownInterior ?? FindInterior(gray, pageEdges, backgroundLevel, out leaked);
        var text = FindText(gray, interior, backgroundLevel, frame, knownInterior is not null, out var letterHeight, out var letterCount);
        // Lettres reliées au contour (point final contre la pointe de la bulle…) : absentes de l'intérieur trouvé.
        if (knownInterior is null && !leaked)
            letterCount += EdgeLetters.Recover(gray, interior, text, letterHeight, DarkThreshold(backgroundLevel), frame);

        // Couleur et uniformité du fond, hors lettres.
        using var bgMask = new Mat();
        using (var textDilated = text.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(5, 5))))
        {
            Cv2.BitwiseNot(textDilated, bgMask);
            Cv2.BitwiseAnd(bgMask, interior, bgMask);
        }
        Scalar mean = Scalar.All(255), std = Scalar.All(0);
        if (Cv2.CountNonZero(bgMask) > 0) Cv2.MeanStdDev(roi, out mean, out std, bgMask);
        var maxStd = Math.Max(std.Val0, Math.Max(std.Val1, std.Val2));

        if (safeMargin < 0) safeMargin = Math.Max(5, (int)(Math.Min(b.Width, b.Height) * 0.08));
        return new BubbleShape(b, interior, text, mean, maxStd <= 14, letterHeight, letterCount, safeMargin);
    }

    /// <summary>Niveau de gris sous lequel un pixel est une lettre, le contour ou du dessin, pas le fond.</summary>
    private static double DarkThreshold(double backgroundLevel) => Math.Max(40, backgroundLevel - 70);

    /// <summary>Niveau du fond : pixels clairs de la zone centrale (la bulle peut être légèrement teintée).</summary>
    private static double BackgroundLevel(Mat gray)
    {
        var w = gray.Width; var h = gray.Height;
        using var center = new Mat(gray, new Rect(w / 4, h / 4, Math.Max(1, w / 2), Math.Max(1, h / 2)));
        return Percentile(center, 0.85);
    }

    /// <summary>
    /// Intérieur = la zone claire connexe au centre de la bulle, trous des lettres comblés.
    /// On n'utilise PAS de fermeture morphologique large : elle ferait déborder la zone par-dessus
    /// le contour vers les marges blanches ou les nuages.
    /// </summary>
    private static Mat FindInterior(Mat gray, PageEdges pageEdges, double backgroundLevel, out bool leaked)
    {
        var w = gray.Width; var h = gray.Height;
        var threshold = Math.Max(90, backgroundLevel - 45);

        using var bright = gray.Threshold(threshold, 255, ThresholdTypes.Binary);
        // Érosion légère : coupe les « ponts » d'un ou deux pixels à travers un contour fin ou anticrénelé.
        using var eroded = bright.Erode(Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)));
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(eroded, labels, stats, centroids, PixelConnectivity.Connectivity4);

        // La composante la plus présente dans l'ellipse centrale.
        var votes = new int[n];
        var li = labels.GetGenericIndexer<int>();
        double cx = w / 2.0, cy = h / 2.0, rx = w * 0.35, ry = h * 0.35;
        for (var y = (int)(cy - ry); y < cy + ry; y++)
        for (var x = (int)(cx - rx); x < cx + rx; x++)
        {
            if (y < 0 || y >= h || x < 0 || x >= w) continue;
            var dx = (x - cx) / rx; var dy = (y - cy) / ry;
            if (dx * dx + dy * dy > 1) continue;
            var l = li[y, x];
            if (l > 0) votes[l]++;
        }
        var best = Enumerable.Range(1, Math.Max(0, n - 1)).DefaultIfEmpty(0).MaxBy(l => l < votes.Length ? votes[l] : 0);

        var interior = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
        if (best > 0 && votes[best] > 0)
        {
            using var component = new Mat();
            Cv2.Compare(labels, Scalar.All(best), component, CmpTypes.EQ);
            var joined = JoinAcrossFaintLines(gray, labels, stats, n, best, component, backgroundLevel, pageEdges);
            joined |= JoinTranslucentZones(gray, component, backgroundLevel, pageEdges);
            if (joined)
            {
                // Refermer la bande du trait entre les morceaux réunis avant de remplir le contour.
                Cv2.MorphologyEx(component, component, MorphTypes.Close, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(9, 9)));
            }
            // Combler les trous (les lettres) en remplissant le contour extérieur.
            Cv2.FindContours(component, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxNone);
            Cv2.DrawContours(interior, contours, -1, Scalar.All(255), thickness: -1);
            Cv2.Dilate(interior, interior, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)));
        }

        // Bulle « cri » au contour hérissé : l'intérieur s'échappe par les fentes entre les traits jusqu'au fond
        // blanc de la page. On coupe ces passages étroits avant de conclure que le cadre est trop petit.
        if (best > 0 && TouchesBorder(interior, pageEdges) > 0.15 && CloseNarrowLeaks(bright, (cx, cy, rx, ry), pageEdges) is { } sealedInterior)
        {
            interior.Dispose();
            interior = sealedInterior;
        }

        // Si la zone touche largement les bords du rectangle, elle a fui (marge blanche, nuage…) :
        // on la limite à l'ellipse inscrite, légèrement agrandie.
        leaked = best == 0 || TouchesBorder(interior, pageEdges) > 0.15;
        if (leaked)
        {
            using var ellipse = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
            ellipse.Ellipse(new Point(w / 2, h / 2), new Size((int)(w * 0.52), (int)(h * 0.52)), 0, 0, 360, Scalar.All(255), -1);
            if (best == 0) ellipse.CopyTo(interior);
            else Cv2.BitwiseAnd(interior, ellipse, interior);
        }
        return interior;
    }

    /// <summary>
    /// Bulle un peu transparente posée à cheval sur deux fonds (marge noire entre deux cases et dessin clair, par
    /// exemple) : une partie paraît gris clair, l'autre blanche, et le seuil du blanc ne garde que la partie blanche.
    /// On étend <paramref name="component"/> à toute la zone unie qui n'est pas assez sombre pour être du texte ou
    /// le contour, si la partie ajoutée est grande, unie (pas du dessin) et ne fait pas fuir l'intérieur hors du cadre.
    /// </summary>
    private static bool JoinTranslucentZones(Mat gray, Mat component, double backgroundLevel, PageEdges pageEdges)
    {
        var w = gray.Width; var h = gray.Height;
        using var light = gray.Threshold(Math.Max(40, backgroundLevel - 70), 255, ThresholdTypes.Binary);
        using var eroded = light.Erode(Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)));
        using var labels = new Mat();
        var n = Cv2.ConnectedComponents(eroded, labels, PixelConnectivity.Connectivity4);
        if (n <= 1) return false;

        // Zone claire qui contient l'essentiel de l'intérieur actuel.
        var overlap = new int[n];
        var li = labels.GetGenericIndexer<int>();
        var ci = component.GetGenericIndexer<byte>();
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            if (ci[y, x] != 0) overlap[li[y, x]]++;
        var zone = Enumerable.Range(1, n - 1).MaxBy(l => overlap[l]);
        if (overlap[zone] == 0) return false;

        using var union = new Mat();
        Cv2.Compare(labels, Scalar.All(zone), union, CmpTypes.EQ);
        using var added = new Mat();
        Cv2.Subtract(union, component, added);
        if (Cv2.CountNonZero(added) < 0.03 * w * h) return false;
        // Partie ajoutée unie : un fond de bulle, pas du dessin.
        using var core = added.Erode(Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5)));
        if (Cv2.CountNonZero(core) == 0) return false;
        Cv2.MeanStdDev(gray, out _, out var std, core);
        if (std.Val0 > 12) return false;
        Cv2.BitwiseOr(union, component, union);
        if (TouchesBorder(union, pageEdges) > Math.Max(0.15, TouchesBorder(component, pageEdges) + 0.03)) return false; // fuite : fond de page
        union.CopyTo(component);
        return true;
    }

    /// <summary>
    /// Bulle un peu transparente posée sur le bord d'une case : le trait du bord se voit à travers, en gris clair,
    /// et coupe l'intérieur en morceaux. On réunit à <paramref name="component"/> les grandes zones claires qui n'en
    /// sont séparées que par un trait clair (pas par le contour noir de la bulle), sur une longue distance,
    /// à condition que la réunion ne déborde pas plus du cadre. Retourne true si au moins une zone a été ajoutée.
    /// </summary>
    private static bool JoinAcrossFaintLines(Mat gray, Mat labels, Mat stats, int n, int best, Mat component, double backgroundLevel, PageEdges pageEdges)
    {
        var w = gray.Width; var h = gray.Height;
        var minArea = 0.03 * w * h;
        var minContact = 0.3 * Math.Min(w, h);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(7, 7));
        using var dark = gray.Threshold(DarkThreshold(backgroundLevel), 255, ThresholdTypes.BinaryInv);
        var candidates = Enumerable.Range(1, Math.Max(0, n - 1))
            .Where(l => l != best && stats.At<int>(l, (int)ConnectedComponentsTypes.Area) >= minArea)
            .OrderByDescending(l => stats.At<int>(l, (int)ConnectedComponentsTypes.Area))
            .ToList();
        var joined = false;
        for (var changed = true; changed && candidates.Count > 0;)
        {
            changed = false;
            using var near = component.Dilate(kernel);
            foreach (var l in candidates)
            {
                using var piece = new Mat();
                Cv2.Compare(labels, Scalar.All(l), piece, CmpTypes.EQ);
                // Bande de contact : à quelques pixels des deux zones à la fois.
                using var contact = piece.Dilate(kernel);
                Cv2.BitwiseAnd(contact, near, contact);
                var count = Cv2.CountNonZero(contact);
                if (count == 0) continue;
                var extent = Cv2.BoundingRect(contact);
                if (Math.Max(extent.Width, extent.Height) < minContact) continue; // simple coin qui se touche
                using var darkContact = new Mat();
                Cv2.BitwiseAnd(dark, contact, darkContact);
                // Contour de la bulle (noir) entre les deux : c'est l'extérieur, pas l'autre moitié de la bulle.
                // Les lettres qui chevauchent le trait comptent aussi, d'où une limite assez large.
                // Un trait foncé reste accepté s'il est droit (bord de case) : le contour d'une bulle est courbe.
                var straight = Math.Min(extent.Width, extent.Height) <= 12;
                if (!straight && Cv2.CountNonZero(darkContact) > count * 0.5) continue;
                using var union = new Mat();
                Cv2.BitwiseOr(component, piece, union);
                // Fuite vers le fond de la page : la réunion touche bien plus le cadre et n'a plus la forme ronde
                // d'une bulle. Cadre ajusté au plus près : les deux moitiés touchent le cadre, mais forment une bulle.
                if (TouchesBorder(union, pageEdges) > Math.Max(0.15, TouchesBorder(component, pageEdges) + 0.03)
                    && Solidity(union) < 0.9) continue;
                union.CopyTo(component);
                candidates.Remove(l);
                joined = changed = true;
                break;
            }
        }
        return joined;
    }

    /// <summary>
    /// Lettres = composantes sombres à l'intérieur de la bulle, de taille compatible avec du texte.
    /// Les morceaux de contour (longs, collés au bord de l'intérieur) sont écartés.
    /// </summary>
    private static Mat FindText(Mat gray, Mat interior, double backgroundLevel, Rect? frame, bool rectangle, out double letterHeight, out int letterCount)
    {
        var text = new Mat(gray.Size(), MatType.CV_8UC1, Scalar.All(0));
        letterHeight = 0; letterCount = 0;

        using var dark = gray.Threshold(DarkThreshold(backgroundLevel), 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(dark, interior, dark);
        // Rectangle plein : aucun trait ne le traverse, et ses lettres, hautes par rapport à lui, passeraient pour des traits.
        if (!rectangle) RemoveStraightLines(dark, interior);

        // Bande au bord de l'intérieur : un morceau de contour y passe l'essentiel de son temps.
        using var inner = interior.Erode(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(9, 9)), borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(dark, labels, stats, centroids, PixelConnectivity.Connectivity8);

        var interiorRect = Cv2.BoundingRect(interior);
        var maxH = Math.Max(8, interiorRect.Height * 0.4);
        var maxW = Math.Max(8, interiorRect.Width * 0.9);
        // Cadre serré autour d'une ou deux lignes : une lettre peut faire presque toute la hauteur du cadre.
        if (frame is { } f) maxH = Math.Max(maxH, f.Height * 1.2);
        // Cartouche d'une seule ligne : pareil. Son intérieur ne contient aucun morceau de contour.
        if (rectangle) maxH = Math.Max(maxH, interiorRect.Height * 0.9);
        var heights = new List<int>();
        var keep = new bool[n];
        var li = labels.GetGenericIndexer<int>();
        var ii = inner.GetGenericIndexer<byte>();
        var insideCount = new int[n];
        for (var y = 0; y < labels.Rows; y++)
        for (var x = 0; x < labels.Cols; x++)
        {
            var l = li[y, x];
            if (l > 0 && ii[y, x] != 0) insideCount[l]++;
        }

        for (var l = 1; l < n; l++)
        {
            var cw = stats.At<int>(l, (int)ConnectedComponentsTypes.Width);
            var ch = stats.At<int>(l, (int)ConnectedComponentsTypes.Height);
            var area = stats.At<int>(l, (int)ConnectedComponentsTypes.Area);
            if (area < 3) continue;                       // poussière
            if (ch > maxH || cw > maxW) continue;          // trop grand pour une lettre : contour, dessin
            if (!rectangle && insideCount[l] < area * 0.5) continue;     // collé au bord : morceau de contour
            if (frame is { } fr && !fr.IntersectsWith(new Rect(
                    stats.At<int>(l, (int)ConnectedComponentsTypes.Left), stats.At<int>(l, (int)ConnectedComponentsTypes.Top), cw, ch)))
                continue;                                  // hors du cadre tracé : texte voisin
            keep[l] = true;
            if (ch >= 6) heights.Add(ch);
        }

        var ti = text.GetGenericIndexer<byte>();
        for (var y = 0; y < labels.Rows; y++)
        for (var x = 0; x < labels.Cols; x++)
            if (keep[li[y, x]]) ti[y, x] = 255;
        letterCount = keep.Count(k => k);
        if (heights.Count > 0)
        {
            heights.Sort();
            letterHeight = heights[(int)(heights.Count * 0.75)]; // capitales plutôt que ponctuation
        }
        return text;
    }

    /// <summary>
    /// Bord de case vu à travers une bulle transparente : long trait droit, horizontal ou vertical, qui touche
    /// des lettres et en ferait un seul gros morceau (écarté comme du dessin). On l'enlève des pixels sombres ;
    /// les lettres qu'il traverse gardent le reste de leurs traits.
    /// </summary>
    private static void RemoveStraightLines(Mat dark, Mat interior)
    {
        var box = Cv2.BoundingRect(interior);
        if (box.Width < 20 || box.Height < 20) return;
        using var lines = new Mat(dark.Size(), MatType.CV_8UC1, Scalar.All(0));
        foreach (var size in new[] { new Size(Math.Max(20, box.Width * 2 / 5), 1), new Size(1, Math.Max(20, box.Height * 2 / 5)) })
        {
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, size);
            using var found = dark.MorphologyEx(MorphTypes.Open, kernel);
            Cv2.BitwiseOr(lines, found, lines);
        }
        if (Cv2.CountNonZero(lines) == 0) return;
        Cv2.Dilate(lines, lines, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)));
        Cv2.Subtract(dark, lines, dark);
    }

    /// <summary>
    /// Coupe les passages étroits (fentes entre les traits d'un contour hérissé) qui relient l'intérieur au
    /// reste de la page : érosion de plus en plus forte de la zone claire jusqu'à ce que la composante centrale
    /// ne touche plus les bords, puis reconstruction de cette seule composante (dilatation limitée à la zone claire).
    /// Retourne null si aucune taille ne donne un intérieur fermé et assez grand (cadre vraiment trop petit).
    /// </summary>
    private static Mat? CloseNarrowLeaks(Mat bright, (double Cx, double Cy, double Rx, double Ry) votesCenter, PageEdges pageEdges)
    {
        var w = bright.Width; var h = bright.Height;
        var (cx, cy, rx, ry) = votesCenter;
        var maxK = Math.Max(5, Math.Min(w, h) / 6);
        for (var k = 5; k <= maxK; k += Math.Max(2, k / 3))
        {
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(k, k));
            using var core = bright.Erode(kernel);
            using var labels = new Mat();
            var n = Cv2.ConnectedComponents(core, labels, PixelConnectivity.Connectivity4);
            if (n <= 1) return null;
            var votes = new int[n];
            var li = labels.GetGenericIndexer<int>();
            for (var y = (int)(cy - ry); y < cy + ry; y++)
            for (var x = (int)(cx - rx); x < cx + rx; x++)
            {
                if (y < 0 || y >= h || x < 0 || x >= w) continue;
                var dx = (x - cx) / rx; var dy = (y - cy) / ry;
                if (dx * dx + dy * dy > 1) continue;
                var l = li[y, x];
                if (l > 0) votes[l]++;
            }
            var best = Enumerable.Range(1, n - 1).MaxBy(l => votes[l]);
            if (votes[best] == 0) return null;

            using var component = new Mat();
            Cv2.Compare(labels, Scalar.All(best), component, CmpTypes.EQ);
            // Reconstruction : la composante retrouve sa taille, sans repasser par les fentes coupées.
            Cv2.Dilate(component, component, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(k + 2, k + 2)));
            Cv2.BitwiseAnd(component, bright, component);
            var interior = new Mat(bright.Size(), MatType.CV_8UC1, Scalar.All(0));
            Cv2.FindContours(component, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxNone);
            var largest = contours.OrderByDescending(c => Cv2.ContourArea(c)).Take(1).ToArray();
            Cv2.DrawContours(interior, largest, -1, Scalar.All(255), thickness: -1);
            Cv2.Dilate(interior, interior, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)));

            // Fermé et assez grand pour être la bulle (pas un simple blanc entre deux lettres) : accepté.
            if (TouchesBorder(interior, pageEdges) <= 0.05 && Cv2.CountNonZero(interior) >= 0.2 * w * h) return interior;
            interior.Dispose();
        }
        return null;
    }

    /// <summary>Surface de la zone (trous comblés) rapportée à celle de son enveloppe convexe : proche de 1 pour une bulle.</summary>
    private static double Solidity(Mat mask)
    {
        using var closed = mask.MorphologyEx(MorphTypes.Close, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(9, 9)));
        Cv2.FindContours(closed, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        if (contours.Length == 0) return 0;
        var largest = contours.MaxBy(c => Cv2.ContourArea(c))!;
        var hull = Cv2.ConvexHull(largest);
        var hullArea = Cv2.ContourArea(hull);
        return hullArea <= 0 ? 0 : Cv2.ContourArea(largest) / hullArea;
    }

    /// <summary>Côtés du cadre analysé qui sont sur le bord de l'image.</summary>
    private readonly record struct PageEdges(bool Left, bool Top, bool Right, bool Bottom);

    /// <summary>
    /// Part du tour du cadre touchée par la zone. Les côtés posés sur le bord de l'image ne comptent pas :
    /// une bulle coupée par le bord de la page y touche sans fuir.
    /// </summary>
    private static double TouchesBorder(Mat mask, PageEdges edges = default)
    {
        var w = mask.Width; var h = mask.Height;
        var idx = mask.GetGenericIndexer<byte>();
        int touching = 0, length = 0;
        if (!edges.Top) { length += w; for (var x = 0; x < w; x++) if (idx[0, x] != 0) touching++; }
        if (!edges.Bottom) { length += w; for (var x = 0; x < w; x++) if (idx[h - 1, x] != 0) touching++; }
        if (!edges.Left) { length += h; for (var y = 0; y < h; y++) if (idx[y, 0] != 0) touching++; }
        if (!edges.Right) { length += h; for (var y = 0; y < h; y++) if (idx[y, w - 1] != 0) touching++; }
        return length == 0 ? 0 : touching / (double)length;
    }

    private static double Percentile(Mat gray, double p)
    {
        gray.GetArray(out byte[] values);
        if (values.Length == 0) return 255;
        Array.Sort(values);
        return values[(int)Math.Min(values.Length - 1, values.Length * p)];
    }

    public void Dispose()
    {
        Interior.Dispose();
        TextMask.Dispose();
        EraseMask?.Dispose();
    }
}
