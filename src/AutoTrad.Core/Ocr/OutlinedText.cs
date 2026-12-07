using OpenCvSharp;

namespace AutoTrad.Core.Ocr;

/// <summary>
/// Texte « contouré » : lettres claires entourées d'un trait noir (titres, cris, encadrés).
/// Le masque des lettres sombres ne contient alors que les contours : Tesseract voit des lettres
/// creuses et lit n'importe quoi (« THE CR THE SNAPS »). On reconstruit ici les lettres pleines :
/// l'intérieur de chaque contour, sans les trous des lettres (O, A, R…).
/// </summary>
public static class OutlinedText
{
    /// <summary>Part minimale d'intérieur clair (par rapport au trait sombre) pour tenter la lecture « contouré ».</summary>
    public const double MinFillRatio = 0.35;

    /// <summary>
    /// Lettres pleines en noir sur blanc, agrandies et avec une marge, prêtes pour Tesseract ;
    /// null si le texte ne ressemble pas à du texte contouré.
    /// </summary>
    /// <param name="crop">La bulle découpée (BGR ou gris).</param>
    /// <param name="textMask">Pixels sombres des lettres (ici : les contours), même taille.</param>
    /// <param name="letterHeight">Hauteur typique d'une lettre (px), 0 si inconnue.</param>
    public static Mat? Prepare(Mat crop, Mat textMask, double letterHeight)
    {
        if (textMask.Empty() || Cv2.CountNonZero(textMask) < 20) return null;

        // Agrandi pour que les lettres fassent ~50 px : les jours fins (ouverture d'un C) restent ouverts.
        var scale = letterHeight > 0 ? Math.Clamp(50 / letterHeight, 2.0, 4.0) : 3.0;
        using var gray0 = crop.Channels() == 1 ? crop.Clone() : crop.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var gray = gray0.Resize(new Size(), scale, scale, InterpolationFlags.Cubic);
        using var keepSmall = textMask.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(3, 3)));
        using var keep = keepSmall.Resize(gray.Size(), 0, 0, InterpolationFlags.Nearest);

        // Trait sombre : seuil d'Otsu calculé autour des lettres seulement (pas sur les traits du décor).
        var threshold = OtsuWithin(gray, keep);
        using var dark = gray.Threshold(threshold, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(dark, keep, dark);
        var darkArea = Cv2.CountNonZero(dark);
        if (darkArea == 0) return null;

        using var fill = FillInsideOutlines(dark);
        var fillArea = Cv2.CountNonZero(fill);
        if (fillArea < darkArea * MinFillRatio) return null; // lettres pleines ordinaires : rien à reconstruire

        var result = new Mat();
        using var inverted = new Mat();
        Cv2.BitwiseNot(fill, inverted);
        Cv2.CopyMakeBorder(inverted, result, 20, 20, 20, 20, BorderTypes.Constant, Scalar.All(255));
        return result;
    }

    /// <summary>
    /// Pixels entourés par un nombre pair de contours imbriqués (2, 6…) : l'intérieur clair d'une lettre
    /// contourée. Profondeur 1 = le trait, 2 = la lettre, 3 = le trait intérieur d'un O, 4 = le trou du O.
    /// </summary>
    public static Mat FillInsideOutlines(Mat dark)
    {
        Cv2.FindContours(dark, out var contours, out _, RetrievalModes.Tree, ContourApproximationModes.ApproxNone);
        using var depth = new Mat(dark.Size(), MatType.CV_8UC1, Scalar.All(0));
        using var one = new Mat(dark.Size(), MatType.CV_8UC1, Scalar.All(0));
        for (var i = 0; i < contours.Length; i++)
        {
            one.SetTo(Scalar.All(0));
            Cv2.DrawContours(one, contours, i, Scalar.All(1), thickness: -1);
            Cv2.Add(depth, one, depth);
        }
        // depth % 4 == 2
        using var low = new Mat();
        Cv2.BitwiseAnd(depth, Scalar.All(3), low);
        var fill = new Mat();
        Cv2.Compare(low, Scalar.All(2), fill, CmpTypes.EQ);
        // Le trait n'appartient pas à la lettre, mais ses bords sont inclus par DrawContours : on les retire.
        using var notDark = new Mat();
        Cv2.BitwiseNot(dark, notDark);
        Cv2.BitwiseAnd(fill, notDark, fill);
        return fill;
    }

    private static double OtsuWithin(Mat gray, Mat mask)
    {
        var hist = new double[256];
        var gi = gray.GetGenericIndexer<byte>();
        var mi = mask.GetGenericIndexer<byte>();
        double total = 0;
        for (var y = 0; y < gray.Rows; y++)
        for (var x = 0; x < gray.Cols; x++)
            if (mi[y, x] != 0) { hist[gi[y, x]]++; total++; }
        if (total == 0) return 128;
        double sum = 0;
        for (var i = 0; i < 256; i++) sum += i * hist[i];
        double sumB = 0, wB = 0, best = -1, threshold = 128;
        for (var t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            var wF = total - wB;
            if (wF == 0) break;
            sumB += t * hist[t];
            var mB = sumB / wB;
            var mF = (sum - sumB) / wF;
            var between = wB * wF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; threshold = t; }
        }
        return threshold;
    }
}
