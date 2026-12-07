using AutoTrad.Core.Models;
using AutoTrad.Core.Rendering;
using OpenCvSharp;

namespace AutoTrad.Core.Analysis;

/// <summary>
/// Devine le style du texte d'origine à partir du masque des lettres :
/// - gras : épaisseur du trait rapportée à la hauteur des lettres ;
/// - italique : inclinaison qui rend les traits verticaux les plus nets (projection en colonnes).
/// </summary>
public static class TextStyleDetector
{
    /// <summary>Épaisseur relative (trait / hauteur de lettre) à partir de laquelle le texte est gras, sans point de comparaison.</summary>
    public const double BoldThreshold = 0.15;
    /// <summary>Sur une page, une bulle est en gras si son trait est 25 % plus épais que celui du texte courant.</summary>
    public const double BoldRatio = 1.25;
    /// <summary>Inclinaison (décalage horizontal par pixel de hauteur) à partir de laquelle le texte est italique.</summary>
    public const double ItalicThreshold = 0.08;

    public static FontVariant Detect(Mat textMask, double letterHeight)
    {
        var m = Measure(textMask, letterHeight);
        if (m is null) return FontVariant.Regular;
        return FontVariantExtensions.From(m.Value.Weight >= BoldThreshold, m.Value.Slant >= ItalicThreshold);
    }

    /// <summary>
    /// Fixe le style détecté de chaque bulle de la page. L'épaisseur dépend beaucoup de la police du scan :
    /// on compare donc chaque bulle au texte courant de la page (quartile bas des épaisseurs) quand il y a
    /// assez de bulles, et à un seuil fixe sinon.
    /// </summary>
    public static void Classify(IEnumerable<Bubble> bubbles)
    {
        var measured = bubbles.Where(b => b.TextWeight > 0).ToList();
        var weights = measured.Select(b => b.TextWeight).Order().ToList();
        var threshold = weights.Count >= 3
            ? Math.Max(weights[(weights.Count - 1) / 4] * BoldRatio, 0.12)
            : BoldThreshold;
        foreach (var b in measured)
            b.DetectedStyle = FontVariantExtensions.From(b.TextWeight >= threshold, b.TextSlant >= ItalicThreshold);
    }

    /// <summary>Mesures brutes (épaisseur relative, inclinaison), null s'il n'y a pas assez de texte.</summary>
    public static (double Weight, double Slant)? Measure(Mat textMask, double letterHeight)
    {
        if (letterHeight < 6 || textMask.Empty()) return null;
        var area = Cv2.CountNonZero(textMask);
        if (area < 30) return null;

        // Épaisseur moyenne du trait ≈ 2 × surface / périmètre (contours extérieurs et trous des lettres).
        Cv2.FindContours(textMask, out var contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxNone);
        var perimeter = contours.Sum(c => Cv2.ArcLength(c, true));
        if (perimeter <= 0) return null;
        var stroke = 2.0 * area / perimeter;
        var weight = stroke / letterHeight;

        return (weight, Slant(textMask));
    }

    /// <summary>Inclinaison vers la droite (positive) qui, une fois redressée, donne les colonnes les plus nettes.</summary>
    private static double Slant(Mat mask)
    {
        var xs = new List<int>(); var ys = new List<int>();
        var idx = mask.GetGenericIndexer<byte>();
        for (var y = 0; y < mask.Rows; y++)
        for (var x = 0; x < mask.Cols; x++)
            if (idx[y, x] != 0) { xs.Add(x); ys.Add(y); }

        var cy = mask.Rows / 2.0;
        var pad = mask.Rows; // décalage maximal possible
        var hist = new int[mask.Cols + 2 * pad + 2];
        double bestScore = double.MinValue, best = 0;
        for (var s = -0.40; s <= 0.401; s += 0.02)
        {
            Array.Clear(hist);
            for (var i = 0; i < xs.Count; i++)
            {
                var b = (int)Math.Round(xs[i] + s * (ys[i] - cy)) + pad;
                if (b >= 0 && b < hist.Length) hist[b]++;
            }
            double score = 0;
            foreach (var h in hist) score += (double)h * h;
            if (score > bestScore + 1e-9) { bestScore = score; best = s; }
        }
        return best;
    }
}
