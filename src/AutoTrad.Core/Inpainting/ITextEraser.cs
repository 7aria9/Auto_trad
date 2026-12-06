using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Inpainting;

public interface ITextEraser
{
    /// <summary>Efface le texte d'origine dans la bulle, directement dans l'image (BGR).</summary>
    void Erase(Mat image, Box bubble);
}
