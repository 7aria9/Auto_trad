using OpenCvSharp;

namespace AutoTrad.Core.Ocr;

public interface IOcrEngine
{
    /// <summary>
    /// Lit le texte d'une bulle. <paramref name="bubbleCrop"/> est la bulle découpée (BGR) ;
    /// <paramref name="textMask"/> (même taille, optionnel) indique les pixels des lettres.
    /// </summary>
    string Recognize(Mat bubbleCrop, Mat? textMask = null);
}
