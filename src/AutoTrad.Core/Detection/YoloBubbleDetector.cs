using AutoTrad.Core.Models;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace AutoTrad.Core.Detection;

/// <summary>
/// Détecteur de bulles basé sur un modèle YOLO (v8/v11) exporté en ONNX
/// (ex. <c>yolo export model=bulles.pt format=onnx</c>). Sortie attendue : [1, 4 + classes, N].
/// </summary>
public sealed class YoloBubbleDetector : IBubbleDetector, IDisposable
{
    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly int _inputSize;

    public float ConfidenceThreshold { get; init; } = 0.35f;
    public double IouThreshold { get; init; } = 0.45;
    /// <summary>Classes à garder (null = toutes). Certains modèles séparent bulle / texte hors bulle.</summary>
    public IReadOnlySet<int>? Classes { get; init; }

    public YoloBubbleDetector(string modelPath, int inputSize = 640)
    {
        _session = new InferenceSession(modelPath);
        _inputName = _session.InputMetadata.Keys.First();
        var dims = _session.InputMetadata[_inputName].Dimensions;
        _inputSize = dims.Length == 4 && dims[2] > 0 ? dims[2] : inputSize;
    }

    public IReadOnlyList<(Box Box, float Confidence)> Detect(Mat image)
    {
        // Longues bandes webtoon : découpage en tuiles à peu près carrées qui se chevauchent,
        // sinon l'image réduite à 640 px de haut rendrait les bulles minuscules.
        if (image.Height <= image.Width * 1.5)
            return Nms.Apply(DetectTile(image, 0).ToList(), IouThreshold);

        var tileH = image.Width;
        var step = (int)(tileH * 0.75);
        var all = new List<(Box, float)>();
        for (var y = 0; ; y += step)
        {
            var top = Math.Min(y, image.Height - tileH);
            using var tile = new Mat(image, new Rect(0, top, image.Width, tileH));
            all.AddRange(DetectTile(tile, top));
            if (top + tileH >= image.Height) break;
        }
        return Nms.Apply(all, IouThreshold);
    }

    private IEnumerable<(Box Box, float Confidence)> DetectTile(Mat image, int offsetY)
    {
        // Letterbox : redimensionner en gardant les proportions, compléter en gris.
        var scale = Math.Min((float)_inputSize / image.Width, (float)_inputSize / image.Height);
        var newW = (int)Math.Round(image.Width * scale);
        var newH = (int)Math.Round(image.Height * scale);
        var padX = (_inputSize - newW) / 2;
        var padY = (_inputSize - newH) / 2;

        using var resized = image.Resize(new Size(newW, newH));
        using var canvas = new Mat(new Size(_inputSize, _inputSize), MatType.CV_8UC3, new Scalar(114, 114, 114));
        resized.CopyTo(new Mat(canvas, new Rect(padX, padY, newW, newH)));

        var tensor = new DenseTensor<float>(new[] { 1, 3, _inputSize, _inputSize });
        var indexer = canvas.GetGenericIndexer<Vec3b>();
        for (var y = 0; y < _inputSize; y++)
        for (var x = 0; x < _inputSize; x++)
        {
            var px = indexer[y, x]; // BGR -> RGB
            tensor[0, 0, y, x] = px.Item2 / 255f;
            tensor[0, 1, y, x] = px.Item1 / 255f;
            tensor[0, 2, y, x] = px.Item0 / 255f;
        }

        using var outputs = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_inputName, tensor) });
        var output = outputs.First().AsTensor<float>();
        var channels = output.Dimensions[1];
        var count = output.Dimensions[2];

        var candidates = new List<(Box, float)>();
        for (var i = 0; i < count; i++)
        {
            var bestScore = 0f;
            var bestClass = -1;
            for (var c = 4; c < channels; c++)
            {
                var s = output[0, c, i];
                if (s > bestScore) { bestScore = s; bestClass = c - 4; }
            }
            if (bestScore < ConfidenceThreshold) continue;
            if (Classes is not null && !Classes.Contains(bestClass)) continue;

            var cx = (output[0, 0, i] - padX) / scale;
            var cy = (output[0, 1, i] - padY) / scale;
            var w = output[0, 2, i] / scale;
            var h = output[0, 3, i] / scale;
            var box = new Box((int)(cx - w / 2), (int)(cy - h / 2), (int)w, (int)h).Clamp(image.Width, image.Height);
            if (box.Area > 0) candidates.Add((box with { Y = box.Y + offsetY }, bestScore));
        }

        return candidates;
    }

    public void Dispose() => _session.Dispose();
}
