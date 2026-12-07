using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Analysis;

/// <summary>
/// Cadre pivoté (texte penché) : l'image autour du cadre est redressée dans une vignette où le texte
/// est horizontal. Lecture, effacement et mise en page s'y font comme pour un cadre droit, puis les
/// pixels modifiés sont replacés dans l'image avec le même angle.
/// <para>Angle en degrés, positif = sens des aiguilles d'une montre à l'écran, autour du centre du cadre.</para>
/// </summary>
public sealed class RotatedPatch : IDisposable
{
    /// <summary>Vignette redressée (BGR) : le cadre y est droit.</summary>
    public Mat Image { get; }
    /// <summary>Le cadre dans la vignette.</summary>
    public Box Local { get; }
    public double Angle { get; }
    /// <summary>Centre du cadre dans l'image (px).</summary>
    public Point2d Center { get; }

    private readonly Mat _original;
    private readonly Mat _localToImage; // 2x3, vignette → image

    private RotatedPatch(Mat image, Box local, double angle, Point2d center, Mat localToImage)
    {
        Image = image;
        Local = local;
        Angle = angle;
        Center = center;
        _localToImage = localToImage;
        _original = image.Clone();
    }

    /// <summary>Un angle de moins d'un dixième de degré est traité comme un cadre droit.</summary>
    public static bool IsRotated(double angle) => Math.Abs(NormalizeAngle(angle)) >= 0.1;

    /// <summary>Ramène un angle dans ]-180 ; 180].</summary>
    public static double NormalizeAngle(double angle)
    {
        var a = angle % 360;
        if (a > 180) a -= 360;
        if (a <= -180) a += 360;
        return a;
    }

    public static RotatedPatch Extract(Mat image, Box frame, double angle)
    {
        // Marge autour du cadre : l'analyse des textes libres regarde un peu au-delà du cadre.
        var margin = Math.Max(8, Math.Max(frame.Width, frame.Height) / 8);
        var w = Math.Max(1, frame.Width) + 2 * margin;
        var h = Math.Max(1, frame.Height) + 2 * margin;
        var center = new Point2d(frame.X + frame.Width / 2.0, frame.Y + frame.Height / 2.0);
        var m = LocalToImage(center, angle, w, h);

        // On ne tourne que la zone utile : WarpAffine refuse les images de plus de 32 767 px
        // (pages fusionnées, chapitres .cbz), et c'est bien plus rapide.
        var area = SourceArea(m, w, h, image.Width, image.Height);
        using var source = new Mat(image, new Rect(area.X, area.Y, area.Width, area.Height));
        using var local = m.Clone();
        local.Set(0, 2, m.At<double>(0, 2) - area.X);
        local.Set(1, 2, m.At<double>(1, 2) - area.Y);
        var patch = new Mat();
        Cv2.WarpAffine(source, patch, local, new Size(w, h),
            InterpolationFlags.Cubic | InterpolationFlags.WarpInverseMap, BorderTypes.Replicate);
        return new RotatedPatch(patch, new Box(margin, margin, frame.Width, frame.Height), angle, center, m);
    }

    /// <summary>Zone de l'image couverte par la vignette (plus une marge pour l'interpolation), toujours non vide.</summary>
    private static Box SourceArea(Mat localToImage, int w, int h, int imageWidth, int imageHeight)
    {
        double a = localToImage.At<double>(0, 0), b = localToImage.At<double>(0, 1), tx = localToImage.At<double>(0, 2);
        double c = localToImage.At<double>(1, 0), d = localToImage.At<double>(1, 1), ty = localToImage.At<double>(1, 2);
        var xs = new[] { tx, a * w + tx, b * h + tx, a * w + b * h + tx };
        var ys = new[] { ty, c * w + ty, d * h + ty, c * w + d * h + ty };
        var x0 = Math.Clamp((int)Math.Floor(xs.Min()) - 3, 0, imageWidth - 1);
        var y0 = Math.Clamp((int)Math.Floor(ys.Min()) - 3, 0, imageHeight - 1);
        var x1 = Math.Clamp((int)Math.Ceiling(xs.Max()) + 3, x0 + 1, imageWidth);
        var y1 = Math.Clamp((int)Math.Ceiling(ys.Max()) + 3, y0 + 1, imageHeight);
        return new Box(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Matrice vignette → image : rotation autour du centre du cadre.</summary>
    private static Mat LocalToImage(Point2d center, double angle, int w, int h)
    {
        var r = angle * Math.PI / 180;
        double c = Math.Cos(r), s = Math.Sin(r);
        var m = new Mat(2, 3, MatType.CV_64FC1);
        m.Set(0, 0, c); m.Set(0, 1, -s); m.Set(0, 2, center.X - c * w / 2.0 + s * h / 2.0);
        m.Set(1, 0, s); m.Set(1, 1, c); m.Set(1, 2, center.Y - s * w / 2.0 - c * h / 2.0);
        return m;
    }

    /// <summary>Point de la vignette → point de l'image.</summary>
    public Point2d ToImage(double x, double y)
    {
        var r = Angle * Math.PI / 180;
        double c = Math.Cos(r), s = Math.Sin(r);
        double dx = x - Image.Width / 2.0, dy = y - Image.Height / 2.0;
        return new Point2d(Center.X + c * dx - s * dy, Center.Y + s * dx + c * dy);
    }

    /// <summary>
    /// Replace dans <paramref name="image"/> les pixels de la vignette modifiés depuis l'extraction
    /// (lettres effacées, par exemple). Le reste de l'image n'est pas touché, donc pas rééchantillonné.
    /// </summary>
    public void PasteChanges(Mat image)
    {
        using var diff = new Mat();
        Cv2.Absdiff(Image, _original, diff);
        using var gray = diff.Channels() == 1 ? diff.Clone() : diff.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var changed = gray.Threshold(0, 255, ThresholdTypes.Binary);
        if (Cv2.CountNonZero(changed) == 0) return;
        Cv2.Dilate(changed, changed, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(5, 5)));

        var corners = new[] { ToImage(0, 0), ToImage(Image.Width, 0), ToImage(0, Image.Height), ToImage(Image.Width, Image.Height) };
        var x0 = Math.Max(0, (int)Math.Floor(corners.Min(p => p.X)));
        var y0 = Math.Max(0, (int)Math.Floor(corners.Min(p => p.Y)));
        var x1 = Math.Min(image.Width, (int)Math.Ceiling(corners.Max(p => p.X)));
        var y1 = Math.Min(image.Height, (int)Math.Ceiling(corners.Max(p => p.Y)));
        if (x1 <= x0 || y1 <= y0) return;

        using var m = _localToImage.Clone();
        m.Set(0, 2, m.At<double>(0, 2) - x0);
        m.Set(1, 2, m.At<double>(1, 2) - y0);
        var size = new Size(x1 - x0, y1 - y0);
        using var warped = new Mat();
        using var warpedMask = new Mat();
        Cv2.WarpAffine(Image, warped, m, size, InterpolationFlags.Cubic, BorderTypes.Replicate);
        Cv2.WarpAffine(changed, warpedMask, m, size, InterpolationFlags.Nearest, BorderTypes.Constant, Scalar.All(0));
        using var region = new Mat(image, new Rect(x0, y0, size.Width, size.Height));
        warped.CopyTo(region, warpedMask);
    }

    /// <summary>Zone de l'image recouverte par la vignette (là où <see cref="PasteChanges"/> peut écrire), dans l'image.</summary>
    public Box ImageArea(int imageWidth, int imageHeight)
    {
        var corners = new[] { ToImage(0, 0), ToImage(Image.Width, 0), ToImage(0, Image.Height), ToImage(Image.Width, Image.Height) };
        var x0 = Math.Clamp((int)Math.Floor(corners.Min(p => p.X)), 0, imageWidth - 1);
        var y0 = Math.Clamp((int)Math.Floor(corners.Min(p => p.Y)), 0, imageHeight - 1);
        var x1 = Math.Clamp((int)Math.Ceiling(corners.Max(p => p.X)), x0 + 1, imageWidth);
        var y1 = Math.Clamp((int)Math.Ceiling(corners.Max(p => p.Y)), y0 + 1, imageHeight);
        return new Box(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Les quatre coins du cadre pivoté, dans l'image (haut-gauche, haut-droit, bas-droit, bas-gauche).</summary>
    public static Point2d[] Corners(Box frame, double angle)
    {
        var r = angle * Math.PI / 180;
        double c = Math.Cos(r), s = Math.Sin(r);
        double cx = frame.X + frame.Width / 2.0, cy = frame.Y + frame.Height / 2.0;
        double hw = frame.Width / 2.0, hh = frame.Height / 2.0;
        return new[] { (-hw, -hh), (hw, -hh), (hw, hh), (-hw, hh) }
            .Select(p => new Point2d(cx + c * p.Item1 - s * p.Item2, cy + s * p.Item1 + c * p.Item2))
            .ToArray();
    }

    /// <summary>Rectangle droit qui englobe le cadre pivoté.</summary>
    public static Box BoundingBox(Box frame, double angle)
    {
        var p = Corners(frame, angle);
        var x0 = (int)Math.Floor(p.Min(q => q.X)); var y0 = (int)Math.Floor(p.Min(q => q.Y));
        var x1 = (int)Math.Ceiling(p.Max(q => q.X)); var y1 = (int)Math.Ceiling(p.Max(q => q.Y));
        return new Box(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>
    /// Plus petit cadre d'angle <paramref name="angle"/> qui contient tous les cadres donnés
    /// (fusion de bulles penchées).
    /// </summary>
    public static Box Union(IEnumerable<(Box Frame, double Angle)> frames, double angle)
    {
        var r = -angle * Math.PI / 180;
        double c = Math.Cos(r), s = Math.Sin(r);
        // Coins exprimés dans le repère tourné de « angle » (rotation autour de l'origine).
        var pts = frames.SelectMany(f => Corners(f.Frame, f.Angle))
            .Select(p => (X: c * p.X - s * p.Y, Y: s * p.X + c * p.Y)).ToList();
        double u0 = pts.Min(p => p.X), u1 = pts.Max(p => p.X), v0 = pts.Min(p => p.Y), v1 = pts.Max(p => p.Y);
        // Centre ramené dans l'image.
        double uc = (u0 + u1) / 2, vc = (v0 + v1) / 2;
        double cx = c * uc + s * vc, cy = -s * uc + c * vc;
        var w = (int)Math.Ceiling(u1 - u0); var h = (int)Math.Ceiling(v1 - v0);
        return new Box((int)Math.Round(cx - w / 2.0), (int)Math.Round(cy - h / 2.0), w, h);
    }

    public void Dispose()
    {
        Image.Dispose();
        _original.Dispose();
        _localToImage.Dispose();
    }
}
