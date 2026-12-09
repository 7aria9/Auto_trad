using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace AutoTrad.Core.Ocr;

/// <summary>
/// OCR local avec les modèles PaddleOCR (PP-OCR, licence Apache 2.0) exécutés par ONNX Runtime :
/// 1) un modèle de détection (DBNet) trouve les lignes de texte dans la bulle,
/// 2) un modèle de reconnaissance (CTC) lit chaque ligne.
/// Lit directement l'image en couleur : lettres contourées, dégradés, fonds dessinés…
/// là où Tesseract a besoin d'un texte noir sur blanc. Gratuit, rien ne sort de l'ordinateur.
/// Fichiers attendus : <c>det.onnx</c> et <c>rec.onnx</c> (le dictionnaire de caractères est dans rec.onnx).
/// </summary>
public sealed class PaddleOcrEngine : IOcrEngine, IDisposable
{
    public const string DetectionFile = "det.onnx";
    public const string RecognitionFile = "rec.onnx";

    private readonly InferenceSession _det;
    private readonly InferenceSession _rec;
    private readonly string[] _characters;
    private readonly string _detInput;
    private readonly string _recInput;

    /// <summary>
    /// Côté minimal de l'image donnée au détecteur : les petites bulles sont agrandies jusque-là.
    /// 320 suffit pour des bulles (PaddleOCR prend 736 pour des pages entières) et va 2 à 3 fois plus vite.
    /// </summary>
    public int DetectionMinSide { get; init; } = 320;
    /// <summary>Côté maximal, pour ne pas exploser la mémoire sur les grands cadres.</summary>
    public int DetectionMaxSide { get; init; } = 2000;
    /// <summary>Seuil de la carte de probabilité « texte ».</summary>
    public float PixelThreshold { get; init; } = 0.3f;
    /// <summary>Score moyen minimal d'une zone détectée.</summary>
    public float BoxThreshold { get; init; } = 0.5f;
    /// <summary>Agrandissement des zones détectées (le modèle les prédit rétrécies).</summary>
    public float UnclipRatio { get; init; } = 1.6f;
    /// <summary>Confiance minimale (0-1) d'une ligne lue ; en dessous c'est du bruit (dessin, trame).</summary>
    public float MinLineConfidence { get; init; } = 0.5f;

    public PaddleOcrEngine(string modelDirectory)
    {
        var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        _det = new InferenceSession(Path.Combine(modelDirectory, DetectionFile), options);
        _rec = new InferenceSession(Path.Combine(modelDirectory, RecognitionFile), options);
        _detInput = _det.InputMetadata.Keys.First();
        _recInput = _rec.InputMetadata.Keys.First();
        if (!_rec.ModelMetadata.CustomMetadataMap.TryGetValue("character", out var dict))
            throw new InvalidDataException($"{RecognitionFile} : dictionnaire de caractères absent du modèle.");
        // Indice 0 = « blanc » du CTC, puis le dictionnaire, puis l'espace.
        _characters = ["", .. dict.Split('\n').Select(c => c.TrimEnd('\r')), " "];
    }

    /// <summary>Les deux modèles sont-ils présents dans ce dossier ?</summary>
    public static bool ModelsExist(string modelDirectory) =>
        File.Exists(Path.Combine(modelDirectory, DetectionFile)) && File.Exists(Path.Combine(modelDirectory, RecognitionFile));

    /// <summary>
    /// Part minimale de lettres du masque dans une ligne, relativement à la ligne qui en a le plus.
    /// En dessous, la ligne n'est pas dans la bulle : texte d'une bulle voisine dont un coin entre dans le cadre.
    /// </summary>
    public double MinMaskShare { get; init; } = 0.2;

    /// <summary>
    /// Lit la bulle. Avec un <paramref name="textMask"/>, les lignes détectées qui ne contiennent (presque) aucune
    /// lettre du masque sont ignorées : c'est le texte d'une bulle voisine qui chevauche le rectangle.
    /// </summary>
    public string Recognize(Mat bubbleCrop, Mat? textMask = null)
    {
        var lines = ReadLines(bubbleCrop, textMask);
        return TextCleanup.Normalize(string.Join('\n', lines.Select(l => l.Text)));
    }

    /// <summary>Lignes lues, de haut en bas puis de gauche à droite, avec leur confiance (0-1).</summary>
    public IReadOnlyList<(string Text, float Confidence, Rect Box)> ReadLines(Mat image, Mat? textMask = null)
    {
        if (image.Empty() || image.Width < 4 || image.Height < 4) return [];
        using var bgr = image.Channels() switch
        {
            1 => image.CvtColor(ColorConversionCodes.GRAY2BGR),
            4 => image.CvtColor(ColorConversionCodes.BGRA2BGR),
            _ => image.Clone(),
        };
        // Marge recopiée du bord : le détecteur rate les lettres collées au bord (points de suspension…).
        var pad = Math.Max(8, Math.Min(bgr.Width, bgr.Height) / 10);
        using var padded = new Mat();
        Cv2.CopyMakeBorder(bgr, padded, pad, pad, pad, pad, BorderTypes.Replicate);
        var boxes = Detect(padded);
        if (textMask is not null && textMask.Size() == bgr.Size() && Cv2.CountNonZero(textMask) > 0)
            boxes = KeepMaskedLines(boxes, textMask, pad);
        var result = new List<(string, float, Rect)>();
        foreach (var box in SortReadingOrder(boxes))
        {
            using var line = CropLine(padded, box);
            if (line.Empty()) continue;
            var (text, confidence) = RecognizeLine(line);
            if (string.IsNullOrWhiteSpace(text) || confidence < MinLineConfidence) continue;
            var r = box.BoundingRect();
            result.Add((text.Trim(), confidence, new Rect(r.X - pad, r.Y - pad, r.Width, r.Height)));
        }
        return result;
    }

    // ---------- Détection des lignes (DBNet) ----------

    private List<RotatedRect> Detect(Mat bgr)
    {
        int h = bgr.Height, w = bgr.Width;
        var ratio = 1.0;
        if (Math.Min(h, w) < DetectionMinSide) ratio = (double)DetectionMinSide / Math.Min(h, w);
        if (Math.Max(h, w) * ratio > DetectionMaxSide) ratio = (double)DetectionMaxSide / Math.Max(h, w);
        var rh = Math.Max(32, (int)Math.Round(h * ratio / 32) * 32);
        var rw = Math.Max(32, (int)Math.Round(w * ratio / 32) * 32);
        using var resized = bgr.Resize(new Size(rw, rh));

        var input = ToTensor(resized, rh, rw);
        using var outputs = _det.Run([NamedOnnxValue.CreateFromTensor(_detInput, input)]);
        var prob = outputs.First().AsTensor<float>(); // [1, 1, H, W]
        int ph = prob.Dimensions[2], pw = prob.Dimensions[3];
        using var probMat = new Mat(ph, pw, MatType.CV_32FC1);
        var pi = probMat.GetGenericIndexer<float>();
        for (var y = 0; y < ph; y++)
        for (var x = 0; x < pw; x++)
            pi[y, x] = prob[0, 0, y, x];

        using var bitmap = probMat.Threshold(PixelThreshold, 255, ThresholdTypes.Binary);
        using var bitmap8 = new Mat();
        bitmap.ConvertTo(bitmap8, MatType.CV_8UC1);
        Cv2.Dilate(bitmap8, bitmap8, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2, 2)));
        Cv2.FindContours(bitmap8, out var contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxSimple);

        double sx = (double)w / pw, sy = (double)h / ph;
        var boxes = new List<RotatedRect>();
        foreach (var contour in contours.Take(1000))
        {
            var rect = Cv2.MinAreaRect(contour);
            if (Math.Min(rect.Size.Width, rect.Size.Height) < 3) continue;
            if (BoxScore(probMat, rect) < BoxThreshold) continue;
            // Le modèle prédit des zones rétrécies : on les agrandit d'une distance aire × ratio / périmètre.
            var area = rect.Size.Width * rect.Size.Height;
            var perimeter = 2 * (rect.Size.Width + rect.Size.Height);
            var d = area * UnclipRatio / perimeter;
            var grown = new RotatedRect(rect.Center, new Size2f(rect.Size.Width + 2 * d, rect.Size.Height + 2 * d), rect.Angle);
            if (Math.Min(grown.Size.Width, grown.Size.Height) < 5) continue;
            var scaled = new RotatedRect(
                new Point2f((float)(grown.Center.X * sx), (float)(grown.Center.Y * sy)),
                ScaleSize(grown, sx, sy), grown.Angle);
            if (scaled.Size.Width <= 3 || scaled.Size.Height <= 3) continue;
            boxes.Add(scaled);
        }
        return boxes;
    }

    /// <summary>Garde les lignes qui contiennent des lettres du masque (densité relative à la ligne la plus fournie).</summary>
    private List<RotatedRect> KeepMaskedLines(List<RotatedRect> boxes, Mat textMask, int pad)
    {
        if (boxes.Count == 0) return boxes;
        using var mask = new Mat();
        using (var dilated = textMask.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(3, 3))))
            Cv2.CopyMakeBorder(dilated, mask, pad, pad, pad, pad, BorderTypes.Constant, Scalar.All(0));
        var density = boxes.Select(b => MaskDensity(mask, b)).ToList();
        var max = density.Max();
        if (max <= 0) return boxes; // masque sans rapport avec les lignes lues : on ne filtre pas
        return boxes.Where((_, i) => density[i] >= max * MinMaskShare).ToList();
    }

    /// <summary>Part des pixels de la zone (rectangle tourné) qui sont des lettres du masque.</summary>
    private static double MaskDensity(Mat mask, RotatedRect rect)
    {
        var pts = rect.Points().Select(p => new Point((int)Math.Round(p.X), (int)Math.Round(p.Y))).ToArray();
        var bounds = Cv2.BoundingRect(pts) & new Rect(0, 0, mask.Width, mask.Height);
        if (bounds.Width <= 0 || bounds.Height <= 0) return 0;
        using var poly = new Mat(bounds.Height, bounds.Width, MatType.CV_8UC1, Scalar.All(0));
        poly.FillPoly([pts.Select(p => new Point(p.X - bounds.X, p.Y - bounds.Y)).ToArray()], Scalar.All(255));
        var area = Cv2.CountNonZero(poly);
        if (area == 0) return 0;
        using var roi = new Mat(mask, bounds);
        using var inside = new Mat();
        Cv2.BitwiseAnd(roi, poly, inside);
        return Cv2.CountNonZero(inside) / (double)area;
    }

    /// <summary>Taille de la zone remise à l'échelle de l'image d'origine (axes du rectangle tourné).</summary>
    private static Size2f ScaleSize(RotatedRect r, double sx, double sy)
    {
        var a = r.Angle * Math.PI / 180;
        var cos = Math.Abs(Math.Cos(a));
        var sin = Math.Abs(Math.Sin(a));
        var fw = Math.Sqrt(Math.Pow(sx * cos, 2) + Math.Pow(sy * sin, 2));
        var fh = Math.Sqrt(Math.Pow(sx * sin, 2) + Math.Pow(sy * cos, 2));
        return new Size2f((float)(r.Size.Width * fw), (float)(r.Size.Height * fh));
    }

    private static double BoxScore(Mat prob, RotatedRect rect)
    {
        var pts = rect.Points().Select(p => new Point((int)Math.Round(p.X), (int)Math.Round(p.Y))).ToArray();
        var bounds = Cv2.BoundingRect(pts) & new Rect(0, 0, prob.Width, prob.Height);
        if (bounds.Width <= 0 || bounds.Height <= 0) return 0;
        using var mask = new Mat(bounds.Height, bounds.Width, MatType.CV_8UC1, Scalar.All(0));
        mask.FillPoly([pts.Select(p => new Point(p.X - bounds.X, p.Y - bounds.Y)).ToArray()], Scalar.All(1));
        using var roi = new Mat(prob, bounds);
        return Cv2.Mean(roi, mask).Val0;
    }

    /// <summary>Lignes triées de haut en bas ; sur une même ligne (hauteurs qui se chevauchent), de gauche à droite.</summary>
    private static IEnumerable<RotatedRect> SortReadingOrder(List<RotatedRect> boxes)
    {
        var sorted = boxes.OrderBy(b => b.BoundingRect().Top).ToList();
        var rows = new List<List<RotatedRect>>();
        foreach (var b in sorted)
        {
            var r = b.BoundingRect();
            var row = rows.FirstOrDefault(row =>
            {
                var first = row[0].BoundingRect();
                var overlap = Math.Min(first.Bottom, r.Bottom) - Math.Max(first.Top, r.Top);
                return overlap > 0.5 * Math.Min(first.Height, r.Height);
            });
            if (row is null) rows.Add([b]);
            else row.Add(b);
        }
        return rows.SelectMany(row => row.OrderBy(b => b.BoundingRect().Left));
    }

    /// <summary>Découpe la ligne redressée (comme get_rotate_crop_image de PaddleOCR).</summary>
    private static Mat CropLine(Mat image, RotatedRect box)
    {
        var pts = box.Points();
        // Ordre : haut-gauche, haut-droite, bas-droite, bas-gauche.
        var bySum = pts.OrderBy(p => p.X + p.Y).ToArray();
        var byDiff = pts.OrderBy(p => p.Y - p.X).ToArray();
        Point2f tl = bySum[0], br = bySum[3], tr = byDiff[0], bl = byDiff[3];
        var width = (int)Math.Max(Dist(tl, tr), Dist(bl, br));
        var height = (int)Math.Max(Dist(tl, bl), Dist(tr, br));
        if (width < 2 || height < 2) return new Mat();
        using var m = Cv2.GetPerspectiveTransform(
            [tl, tr, br, bl],
            [new Point2f(0, 0), new Point2f(width, 0), new Point2f(width, height), new Point2f(0, height)]);
        var crop = new Mat();
        Cv2.WarpPerspective(image, crop, m, new Size(width, height), InterpolationFlags.Cubic, BorderTypes.Replicate);
        if (crop.Height >= crop.Width * 1.5)
        {
            // Ligne verticale : on la couche pour la lire.
            Cv2.Rotate(crop, crop, RotateFlags.Rotate90Counterclockwise);
        }
        return crop;
    }

    private static double Dist(Point2f a, Point2f b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // ---------- Lecture d'une ligne (CTC) ----------

    private (string Text, float Confidence) RecognizeLine(Mat line)
    {
        const int height = 48;
        var width = Math.Max(1, (int)Math.Ceiling(height * (double)line.Width / line.Height));
        var tensorWidth = Math.Max(320, width);
        using var resized = line.Resize(new Size(width, height));
        var input = new DenseTensor<float>([1, 3, height, tensorWidth]); // zéros = remplissage, comme PaddleOCR
        var idx = resized.GetGenericIndexer<Vec3b>();
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var px = idx[y, x];
            input[0, 0, y, x] = px.Item0 / 127.5f - 1;
            input[0, 1, y, x] = px.Item1 / 127.5f - 1;
            input[0, 2, y, x] = px.Item2 / 127.5f - 1;
        }
        using var outputs = _rec.Run([NamedOnnxValue.CreateFromTensor(_recInput, input)]);
        var probs = outputs.First().AsTensor<float>(); // [1, T, classes]
        int steps = probs.Dimensions[1], classes = probs.Dimensions[2];
        var sb = new System.Text.StringBuilder();
        double sum = 0;
        var kept = 0;
        var previous = -1;
        for (var t = 0; t < steps; t++)
        {
            var best = 0;
            var bestP = float.MinValue;
            for (var c = 0; c < classes; c++)
            {
                var p = probs[0, t, c];
                if (p > bestP) { bestP = p; best = c; }
            }
            if (best != 0 && best != previous && best < _characters.Length)
            {
                sb.Append(_characters[best]);
                sum += bestP;
                kept++;
            }
            previous = best;
        }
        return (sb.ToString(), kept == 0 ? 0 : (float)(sum / kept));
    }

    private static DenseTensor<float> ToTensor(Mat bgr, int h, int w)
    {
        var tensor = new DenseTensor<float>([1, 3, h, w]);
        var idx = bgr.GetGenericIndexer<Vec3b>();
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var px = idx[y, x];
            tensor[0, 0, y, x] = px.Item0 / 127.5f - 1;
            tensor[0, 1, y, x] = px.Item1 / 127.5f - 1;
            tensor[0, 2, y, x] = px.Item2 / 127.5f - 1;
        }
        return tensor;
    }

    public void Dispose()
    {
        _det.Dispose();
        _rec.Dispose();
    }
}
