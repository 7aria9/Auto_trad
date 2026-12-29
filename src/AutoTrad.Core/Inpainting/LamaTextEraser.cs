using System.Runtime.InteropServices;
using AutoTrad.Core.Analysis;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace AutoTrad.Core.Inpainting;

/// <summary>
/// Efface les lettres avec LaMa (« Large Mask inpainting », Samsung AI, licence Apache 2.0), un modèle d'IA
/// exécuté en local par ONNX Runtime : il redessine le fond caché par les lettres (dégradés, trames,
/// décors) au lieu de le flouter comme l'inpainting OpenCV.
/// <para>
/// Fond uni : repeint directement avec la couleur du fond (instantané et exact), LaMa ne sert pas.
/// Le modèle travaille sur une vignette locale autour des lettres, jamais sur l'image entière
/// (les chapitres fusionnés dépassent 32 767 px de haut) ; seuls les pixels du masque sont remplacés.
/// </para>
/// Fichier attendu : <c>lama.onnx</c> (entrées image [1,3,512,512] RGB 0-1 et mask [1,1,512,512], sortie RGB 0-255).
/// </summary>
public sealed class LamaTextEraser : ITextEraser, IDisposable
{
    public const string ModelFile = "lama.onnx";
    /// <summary>Taille d'entrée du modèle (fixe).</summary>
    public const int InputSize = 512;

    private readonly string _modelPath;
    private readonly Lazy<InferenceSession> _session;
    private readonly OpenCvTextEraser _flat = new();

    /// <summary>Élargissement du masque des lettres (anticrénelage, halo des lettres contourées).</summary>
    public int Dilation { get; init; } = 4;
    /// <summary>Élargissement supplémentaire du masque des textes libres (titres), en pixels.</summary>
    public int EdgeDilation { get; init; } = 3;

    public LamaTextEraser(string modelPath)
    {
        _modelPath = modelPath;
        // Chargement au premier effacement : l'appli démarre sans attendre les ~90 Mo du modèle.
        _session = new Lazy<InferenceSession>(() =>
            new InferenceSession(_modelPath, new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL }),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Le modèle est-il présent dans ce dossier ?</summary>
    public static bool ModelExists(string modelDirectory) => File.Exists(Path.Combine(modelDirectory, ModelFile));

    public void Erase(Mat image, BubbleShape shape)
    {
        if (shape.LetterCount == 0) return;
        if (shape.UniformBackground && !shape.IsFreeText)
        {
            _flat.Erase(image, shape);
            return;
        }
        Rebuild(image, shape);
    }

    public void Rebuild(Mat image, BubbleShape shape)
    {
        if (shape.LetterCount == 0) return;
        var b = shape.Bounds;
        using var mask = OpenCvTextEraser.BuildMask(shape, Dilation);
        if (Cv2.CountNonZero(mask) == 0) return;
        if (shape.EraseMask is not null && EdgeDilation > 0)
        {
            // Textes libres : le masque s'arrête au bord du contour ; on prend aussi son liseré anticrénelé,
            // sinon LaMa le prend pour du dessin et redessine un fantôme des lettres.
            Cv2.Dilate(mask, mask, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * EdgeDilation + 1, 2 * EdgeDilation + 1)));
            Cv2.BitwiseAnd(mask, shape.Interior, mask);
        }

        // Zone des lettres, dans l'image ; le masque restant à remplir y est recopié.
        var local = Cv2.BoundingRect(mask);
        var letters = new Rect(local.X + b.X, local.Y + b.Y, local.Width, local.Height);
        using var remaining = new Mat(mask, local).Clone();

        // Le modèle voit le dessin à sa vraie résolution : une vignette de 512 px par case.
        // Grand titre : plusieurs cases, remplies l'une après l'autre ; chaque case voit le résultat des précédentes
        // comme du dessin, et les lettres pas encore effacées comme des trous.
        foreach (var cell in Cells(letters))
        {
            using var cellMask = new Mat(remaining, new Rect(cell.X - letters.X, cell.Y - letters.Y, cell.Width, cell.Height));
            if (Cv2.CountNonZero(cellMask) == 0) continue;

            var window = Window(cell, image.Width, image.Height);
            using var windowMask = new Mat(window.Height, window.Width, MatType.CV_8UC1, Scalar.All(0));
            var inter = window.Intersect(letters);
            using (var src = new Mat(remaining, new Rect(inter.X - letters.X, inter.Y - letters.Y, inter.Width, inter.Height)))
            using (var dst = new Mat(windowMask, new Rect(inter.X - window.X, inter.Y - window.Y, inter.Width, inter.Height)))
                src.CopyTo(dst);

            using var region = new Mat(image, window);
            using var filled = Inpaint(region, windowMask);
            // On ne garde que la case : ses bords voyaient moins de contexte.
            var inCell = new Rect(cell.X - window.X, cell.Y - window.Y, cell.Width, cell.Height);
            using (var cellFilled = new Mat(filled, inCell))
            using (var cellImage = new Mat(region, inCell))
                cellFilled.CopyTo(cellImage, cellMask);
            cellMask.SetTo(Scalar.All(0));
        }
    }

    /// <summary>Contexte gardé autour de chaque case dans la vignette de 512 px.</summary>
    public const int TileContext = 96;

    /// <summary>
    /// Découpe la zone des lettres en cases : une seule si elle tient dans une vignette avec un peu de contexte,
    /// sinon des cases de 512 − 2×<see cref="TileContext"/> px.
    /// </summary>
    public static IEnumerable<Rect> Cells(Rect letters)
    {
        static int Step(int length) => length <= InputSize - 32 ? Math.Max(1, length) : InputSize - 2 * TileContext;
        int sx = Step(letters.Width), sy = Step(letters.Height);
        for (var y = letters.Y; y < letters.Bottom; y += sy)
        for (var x = letters.X; x < letters.Right; x += sx)
            yield return new Rect(x, y, Math.Min(sx, letters.Right - x), Math.Min(sy, letters.Bottom - y));
    }

    /// <summary>Vignette de 512 × 512 centrée sur la case, ramenée dans l'image (plus petite si l'image l'est).</summary>
    public static Rect Window(Rect cell, int imageWidth, int imageHeight)
    {
        int w = Math.Min(InputSize, imageWidth), h = Math.Min(InputSize, imageHeight);
        var x = Math.Clamp(cell.X + cell.Width / 2 - w / 2, 0, imageWidth - w);
        var y = Math.Clamp(cell.Y + cell.Height / 2 - h / 2, 0, imageHeight - h);
        return new Rect(x, y, w, h);
    }

    /// <summary>Reconstruit les pixels du masque dans <paramref name="bgr"/> ; renvoie une image de même taille.</summary>
    internal Mat Inpaint(Mat bgr, Mat mask)
    {
        // Carré : on complète par effet miroir (le modèle attend 512×512, sans déformation).
        var side = Math.Max(bgr.Width, bgr.Height);
        int padRight = side - bgr.Width, padBottom = side - bgr.Height;
        using var square = new Mat();
        using var squareMask = new Mat();
        Cv2.CopyMakeBorder(bgr, square, 0, padBottom, 0, padRight, BorderTypes.Reflect101);
        Cv2.CopyMakeBorder(mask, squareMask, 0, padBottom, 0, padRight, BorderTypes.Constant, Scalar.All(0));

        var size = new Size(InputSize, InputSize);
        using var input = new Mat();
        Cv2.Resize(square, input, size, 0, 0, side > InputSize ? InterpolationFlags.Area : InterpolationFlags.Cubic);
        using var inputMask = new Mat();
        // Area puis seuil > 0 : un trait fin réduit reste masqué.
        Cv2.Resize(squareMask, inputMask, size, 0, 0, side > InputSize ? InterpolationFlags.Area : InterpolationFlags.Nearest);
        Cv2.Threshold(inputMask, inputMask, 0, 255, ThresholdTypes.Binary);

        var session = _session.Value;
        var image = ToTensor(input);
        var maskTensor = MaskTensor(inputMask);
        using var results = session.Run(
        [
            NamedOnnxValue.CreateFromTensor("image", image),
            NamedOnnxValue.CreateFromTensor("mask", maskTensor),
        ]);
        var output = results.First().AsTensor<float>();
        using var result = FromTensor(output);

        using var resized = new Mat();
        Cv2.Resize(result, resized, new Size(side, side), 0, 0, side > InputSize ? InterpolationFlags.Cubic : InterpolationFlags.Area);
        return new Mat(resized, new Rect(0, 0, bgr.Width, bgr.Height)).Clone();
    }

    /// <summary>BGR 8 bits → tenseur RGB [1,3,H,W] en 0-1.</summary>
    private static DenseTensor<float> ToTensor(Mat bgr)
    {
        using var rgb = bgr.CvtColor(ColorConversionCodes.BGR2RGB);
        using var f = new Mat();
        rgb.ConvertTo(f, MatType.CV_32FC3, 1 / 255.0);
        var planes = f.Split();
        var plane = InputSize * InputSize;
        var data = new float[3 * plane];
        try
        {
            for (var c = 0; c < 3; c++)
            {
                using var p = planes[c].IsContinuous() ? planes[c] : planes[c].Clone();
                Marshal.Copy(p.Data, data, c * plane, plane);
            }
        }
        finally { foreach (var p in planes) p.Dispose(); }
        return new DenseTensor<float>(data, [1, 3, InputSize, InputSize]);
    }

    private static DenseTensor<float> MaskTensor(Mat mask)
    {
        using var f = new Mat();
        mask.ConvertTo(f, MatType.CV_32FC1, 1 / 255.0);
        var data = new float[InputSize * InputSize];
        Marshal.Copy(f.Data, data, 0, data.Length);
        return new DenseTensor<float>(data, [1, 1, InputSize, InputSize]);
    }

    /// <summary>Tenseur RGB [1,3,H,W] en 0-255 → image BGR 8 bits.</summary>
    private static Mat FromTensor(Tensor<float> output)
    {
        var plane = InputSize * InputSize;
        var values = output is DenseTensor<float> dense ? dense.Buffer.ToArray() : output.ToArray();
        var channels = new Mat[3];
        try
        {
            for (var c = 0; c < 3; c++)
            {
                channels[c] = new Mat(InputSize, InputSize, MatType.CV_32FC1);
                Marshal.Copy(values, c * plane, channels[c].Data, plane);
            }
            using var rgb = new Mat();
            Cv2.Merge(channels, rgb);
            using var bgr = rgb.CvtColor(ColorConversionCodes.RGB2BGR);
            var result = new Mat();
            bgr.ConvertTo(result, MatType.CV_8UC3); // arrondi et saturation 0-255
            return result;
        }
        finally { foreach (var m in channels) m?.Dispose(); }
    }

    public void Dispose()
    {
        if (_session.IsValueCreated) _session.Value.Dispose();
    }
}
