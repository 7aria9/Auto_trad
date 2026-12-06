using AutoTrad.Core.Analysis;
using OpenCvSharp;

namespace AutoTrad.Core.Inpainting;

public interface ITextEraser
{
    /// <summary>Efface les lettres d'origine de la bulle, directement dans l'image (BGR).</summary>
    void Erase(Mat image, BubbleShape shape);
}
