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

    /// <summary>Confiance minimale (0-100) d'un mot ; en dessous il est écarté sauf s'il ressemble à un vrai mot.</summary>
    public float MinWordConfidence { get; init; } = 55;

    public string Recognize(Mat bubbleCrop, Mat? textMask = null)
    {
        using var prepared = Preprocess(bubbleCrop, textMask);
        var png = prepared.ImEncode(".png");
        lock (_lock)
        {
            using var pix = Pix.LoadFromMemory(png);
            using var page = _engine.Process(pix);
            return TextCleanup.Normalize(ReadWords(page));
        }
    }

    /// <summary>Relit mot par mot pour écarter les « mots » peu fiables (traits, bruit, morceaux de dessin).</summary>
    private string ReadWords(Page page)
    {
        var sb = new System.Text.StringBuilder();
        using var iter = page.GetIterator();
        iter.Begin();
        do
        {
            if (iter.IsAtBeginningOf(PageIteratorLevel.TextLine) && sb.Length > 0) sb.Append('\n');
            var word = iter.GetText(PageIteratorLevel.Word)?.Trim();
            if (string.IsNullOrEmpty(word)) continue;
            if (TextCleanup.KeepWord(word, iter.GetConfidence(PageIteratorLevel.Word), MinWordConfidence))
                sb.Append(word).Append(' ');
        } while (iter.Next(PageIteratorLevel.Word));
        return sb.ToString();
    }

    /// <summary>
    /// Ne garde que les lettres (tout le reste devient blanc : contour, dessin, trame),
    /// agrandit x2 et binarise : nettement meilleur pour les polices de BD.
    /// </summary>
    public static Mat Preprocess(Mat crop, Mat? textMask = null)
    {
        using var gray = crop.Channels() == 1 ? crop.Clone() : crop.CvtColor(ColorConversionCodes.BGR2GRAY);
        if (textMask is not null && Cv2.CountNonZero(textMask) > 0)
        {
            using var keep = textMask.Dilate(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(3, 3)));
            using var outside = new Mat();
            Cv2.BitwiseNot(keep, outside);
            gray.SetTo(Scalar.All(255), outside);
        }
        using var big = gray.Resize(new Size(), 2, 2, InterpolationFlags.Cubic);
        using var bin = new Mat();
        Cv2.Threshold(big, bin, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        // Marge blanche : Tesseract lit mal le texte collé au bord.
        var padded = new Mat();
        Cv2.CopyMakeBorder(bin, padded, 20, 20, 20, 20, BorderTypes.Constant, Scalar.All(255));
        return padded;
    }

    public void Dispose() => _engine.Dispose();
}
