using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Analysis;

/// <summary>
/// Bulle à demi transparente au bord hérissé : un ovale voilé de blanc, entouré de petits traits sombres. Le dessin se
/// voit à travers, avec des clartés très différentes d'un côté à l'autre (marge blanche, arbre, nuit) : aucun seuil de
/// blanc ne donne l'intérieur. On cherche donc directement l'ovale dont le pourtour est, presque partout, lisse et clair
/// au-dedans, sombre et strié au-dehors.
/// </summary>
public static class SpikyOval
{
    /// <summary>Petit côté du cadre à l'échelle de travail : les traits du pourtour y font toujours à peu près la même taille.</summary>
    private const double WorkSize = 160;
    /// <summary>
    /// Bulle opaque quand le fond (70e centile de la clarté au centre, lettres et liseré blanc à part) dépasse ce niveau :
    /// l'analyse habituelle, au pixel près, la trouve.
    /// </summary>
    private const double OpaqueLevel = 240;
    /// <summary>Note moyenne minimale du pourtour (0-1).</summary>
    internal const double MinScore = 0.45;
    /// <summary>Part minimale du pourtour visible qui doit ressembler à un bord hérissé.</summary>
    internal const double MinSupport = 0.8;

    /// <summary>Ovale droit, en pixels de l'image.</summary>
    public readonly record struct Oval(double Cx, double Cy, double A, double B)
    {
        public Box Bounds
        {
            get
            {
                int x = (int)Math.Floor(Cx - A), y = (int)Math.Floor(Cy - B);
                return new Box(x, y, (int)Math.Ceiling(Cx + A) - x, (int)Math.Ceiling(Cy + B) - y);
            }
        }
    }

    /// <summary>Ovale que désigne <paramref name="frame"/> (tracé autour de la bulle ou de son texte), ou null.</summary>
    public static Oval? Find(Mat image, Box frame) => Find(image, frame, out _, out _);

    /// <summary>Même recherche, avec la note moyenne du pourtour et la part du pourtour nettement hérissée.</summary>
    public static Oval? Find(Mat image, Box frame, out double score, out double support)
    {
        score = support = 0;
        frame = frame.Clamp(image.Width, image.Height);
        if (frame.Width < 40 || frame.Height < 30) return null;
        var area = frame.Inflate(frame.Width * 6 / 10, frame.Height * 8 / 10).Clamp(image.Width, image.Height);
        using var roi = new Mat(image, new Rect(area.X, area.Y, area.Width, area.Height));
        using var gray = roi.Channels() == 1 ? roi.Clone() : roi.CvtColor(ColorConversionCodes.BGR2GRAY);
        using (var middle = new Mat(gray, new Rect(frame.X - area.X + frame.Width / 4, frame.Y - area.Y + frame.Height / 4, frame.Width / 2, frame.Height / 2)))
            if (PaperLevel(middle) > OpaqueLevel) return null;

        var scale = Math.Min(1, WorkSize / Math.Min(frame.Width, frame.Height));
        if (scale < 1) Cv2.Resize(gray, gray, new Size(), scale, scale, InterpolationFlags.Area);
        var map = new EdgeMap(gray,
            area.X <= 0, area.Y <= 0, area.Right >= image.Width, area.Bottom >= image.Height);

        double fw = frame.Width * scale, fh = frame.Height * scale;
        double fx = (frame.X - area.X) * scale + fw / 2, fy = (frame.Y - area.Y) * scale + fh / 2;

        // Recherche grossière autour du cadre, puis affinage des meilleurs candidats.
        var candidates = new List<(double Score, Oval Oval)>();
        for (var a = 0.36 * fw; a <= 0.9 * fw; a *= 1.09)
        for (var b = 0.34 * fh; b <= 1.05 * fh; b *= 1.09)
        {
            if (a < b * 0.8 || a > b * 6) continue;
            for (var dx = -0.3 * fw; dx <= 0.3 * fw; dx += 0.06 * a)
            for (var dy = -0.3 * fh; dy <= 0.3 * fh; dy += 0.06 * b)
            {
                var oval = new Oval(fx + dx, fy + dy, a, b);
                var s = map.Score(oval, 40, out _);
                if (s > 0.2) candidates.Add((s, oval));
            }
        }
        if (candidates.Count == 0) return null;
        var best = (Score: double.MinValue, Oval: default(Oval));
        foreach (var start in candidates.OrderByDescending(c => c.Score).Take(12))
        {
            var refined = Refine(map, start.Oval);
            if (refined.Score > best.Score) best = refined;
        }

        score = map.Score(best.Oval, 180, out support);
        if (score < MinScore || support < MinSupport) return null;
        var o = best.Oval;
        return new Oval(area.X + o.Cx / scale, area.Y + o.Cy / scale, o.A / scale, o.B / scale);
    }

    private static (double Score, Oval Oval) Refine(EdgeMap map, Oval oval)
    {
        var best = map.Score(oval, 90, out _);
        for (var step = 4.0; step >= 0.5; step /= 2)
            for (var improved = true; improved;)
            {
                improved = false;
                foreach (var next in new[]
                {
                    oval with { Cx = oval.Cx - step }, oval with { Cx = oval.Cx + step },
                    oval with { Cy = oval.Cy - step }, oval with { Cy = oval.Cy + step },
                    oval with { A = oval.A - step }, oval with { A = oval.A + step },
                    oval with { B = oval.B - step }, oval with { B = oval.B + step },
                    // Un seul bord bouge, les trois autres restent.
                    oval with { Cx = oval.Cx - step, A = oval.A + step }, oval with { Cx = oval.Cx + step, A = oval.A + step },
                    oval with { Cx = oval.Cx - step, A = oval.A - step }, oval with { Cx = oval.Cx + step, A = oval.A - step },
                    oval with { Cy = oval.Cy - step, B = oval.B + step }, oval with { Cy = oval.Cy + step, B = oval.B + step },
                    oval with { Cy = oval.Cy - step, B = oval.B - step }, oval with { Cy = oval.Cy + step, B = oval.B - step },
                })
                {
                    if (next.A < 15 || next.B < 12) continue;
                    var s = map.Score(next, 90, out _);
                    if (s <= best + 1e-6) continue;
                    (best, oval, improved) = (s, next, true);
                }
            }
        return (best, oval);
    }

    /// <summary>Clarté moyenne et « striure » (écart type local) en chaque point, pour noter vite un pourtour.</summary>
    private sealed class EdgeMap
    {
        private readonly int _w, _h;
        private readonly float[] _level, _texture;
        private readonly bool _left, _top, _right, _bottom;

        public EdgeMap(Mat gray, bool left, bool top, bool right, bool bottom)
        {
            (_w, _h, _left, _top, _right, _bottom) = (gray.Width, gray.Height, left, top, right, bottom);
            using var f = new Mat();
            gray.ConvertTo(f, MatType.CV_32F);
            using var mean = f.Blur(new Size(5, 5));
            using var square = f.Mul(f).ToMat();
            using var meanSquare = square.Blur(new Size(5, 5));
            mean.GetArray(out _level);
            meanSquare.GetArray(out _texture);
            for (var i = 0; i < _texture.Length; i++)
                _texture[i] = MathF.Sqrt(Math.Max(0, _texture[i] - _level[i] * _level[i]));
        }

        /// <summary>
        /// Note moyenne (-1 à 1) du pourtour visible ; <paramref name="support"/> = part de ce pourtour nettement hérissée.
        /// Les points hors de la page ne comptent pas ; un ovale qui sort de la zone étudiée ailleurs est refusé.
        /// </summary>
        public double Score(Oval o, int samples, out double support)
        {
            support = 0;
            double sum = 0;
            int seen = 0, good = 0;
            for (var i = 0; i < samples; i++)
            {
                var (sin, cos) = Math.SinCos(2 * Math.PI * (i + 0.5) / samples);
                // Normale à l'ovale.
                double nx = cos / o.A, ny = sin / o.B;
                var norm = Math.Sqrt(nx * nx + ny * ny);
                nx /= norm; ny /= norm;
                double x = o.Cx + o.A * cos, y = o.Cy + o.B * sin;
                int ox = (int)(x + 11 * nx), oy = (int)(y + 11 * ny);
                if (ox < 0 || oy < 0 || ox >= _w || oy >= _h)
                {
                    if ((ox < 0 && _left) || (oy < 0 && _top) || (ox >= _w && _right) || (oy >= _h && _bottom)) continue;
                    return -1;
                }
                int inside = (int)(y - 4.5 * ny) * _w + (int)(x - 4.5 * nx);
                int near = (int)(y + 4.5 * ny) * _w + (int)(x + 4.5 * nx);
                var far = oy * _w + ox;
                var darker = Math.Clamp((_level[inside] - _level[near]) / 40, -1, 1);
                // Striée juste au bord et encore plus loin : des traits, pas un simple contour ni une ligne de texte.
                var striped = Math.Clamp((Math.Min(_texture[near], _texture[far] * 1.5) - _texture[inside]) / 15, -1, 1);
                var s = 0.5 * darker + 0.5 * striped;
                sum += s;
                seen++;
                if (s > 0.2) good++;
            }
            if (seen < samples * 0.55) return -1;
            support = good / (double)seen;
            return sum / seen;
        }
    }

    private static double PaperLevel(Mat gray)
    {
        using var copy = gray.Clone();
        copy.GetArray(out byte[] values);
        Array.Sort(values);
        return values[values.Length * 7 / 10];
    }
}
