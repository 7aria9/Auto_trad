using AutoTrad.Core.Inpainting;
using OpenCvSharp;
using Tesseract;

namespace AutoTrad.Core.Ocr;

/// <summary>
/// OCR local avec Tesseract (anglais par défaut). Il faut le fichier <c>eng.traineddata</c>
/// dans le dossier <c>tessdata</c> (voir README).
/// </summary>
public sealed class TesseractOcrEngine : IOcrEngine, IDisposable
{
    private readonly TesseractEngine _engine;
    private readonly object _lock = new();

    public TesseractOcrEngine(string tessdataPath, string language = "eng")
    {
        _engine = new TesseractEngine(tessdataPath, language, EngineMode.LstmOnly);
        _engine.DefaultPageSegMode = PageSegMode.SingleBlock;
    }

    public string Recognize(Mat bubbleCrop)
    {
        using var prepared = Preprocess(bubbleCrop);
        var png = prepared.ImEncode(".png");
        lock (_lock)
        {
            using var pix = Pix.LoadFromMemory(png);
            using var page = _engine.Process(pix);
            return TextCleanup.Normalize(page.GetText());
        }
    }

    /// <summary>Niveaux de gris, masquage hors bulle, agrandissement x2 et binarisation : nettement meilleur pour les polices de BD.</summary>
    public static Mat Preprocess(Mat crop)
    {
        using var gray = crop.Channels() == 1 ? crop.Clone() : crop.CvtColor(ColorConversionCodes.BGR2GRAY);
        // Blanchir tout ce qui est hors de la bulle (dessin dans les coins du rectangle).
        using (var interior = BubbleMask.Interior(gray))
        using (var outside = new Mat())
        {
            Cv2.BitwiseNot(interior, outside);
            gray.SetTo(Scalar.All(255), outside);
        }
        using var big = gray.Resize(new Size(), 2, 2, InterpolationFlags.Cubic);
        var bin = new Mat();
        Cv2.Threshold(big, bin, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        // Ajouter une marge blanche : Tesseract lit mal le texte collé au bord.
        var padded = new Mat();
        Cv2.CopyMakeBorder(bin, padded, 20, 20, 20, 20, BorderTypes.Constant, Scalar.All(255));
        bin.Dispose();
        return padded;
    }

    public void Dispose() => _engine.Dispose();
}
