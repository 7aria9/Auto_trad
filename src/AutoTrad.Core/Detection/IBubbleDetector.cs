using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Detection;

public interface IBubbleDetector
{
    /// <summary>Retourne les rectangles des bulles détectées dans l'image (BGR).</summary>
    IReadOnlyList<(Box Box, float Confidence)> Detect(Mat image);
}
