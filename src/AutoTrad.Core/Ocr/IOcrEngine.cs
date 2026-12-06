using OpenCvSharp;

namespace AutoTrad.Core.Ocr;

public interface IOcrEngine
{
    /// <summary>Lit le texte contenu dans une image de bulle découpée (BGR).</summary>
    string Recognize(Mat bubbleCrop);
}
