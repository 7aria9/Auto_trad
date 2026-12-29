using AutoTrad.Core.Analysis;
using OpenCvSharp;

namespace AutoTrad.Core.Inpainting;

public interface ITextEraser
{
    /// <summary>Efface les lettres d'origine de la bulle, directement dans l'image (BGR).</summary>
    void Erase(Mat image, BubbleShape shape);

    /// <summary>Comme <see cref="Erase"/>, mais redessine toujours le fond, même s'il a été jugé uni (méthode choisie à la main).</summary>
    void Rebuild(Mat image, BubbleShape shape) => Erase(image, shape);
}
