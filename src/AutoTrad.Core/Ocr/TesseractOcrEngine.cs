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
        var (text, confidence) = Read(prepared);
        // Lettres claires cernées de noir : le masque ne contient que les contours, on relit
        // avec les lettres reconstruites pleines et on garde la lecture la plus sûre.
        if (textMask is not null)
        {
            var letterHeight = Analysis.FreeText.LetterHeight(textMask, out _);
            using var filled = OutlinedText.Prepare(bubbleCrop, textMask, letterHeight);
            if (filled is not null)
            {
                var (outlined, outlinedConfidence) = Read(filled);
                if (outlinedConfidence > confidence && outlined.Any(char.IsLetter)) return outlined;
            }
        }
        return text;
    }

    /// <summary>Lit une image déjà préparée (noir sur blanc) : texte nettoyé et confiance moyenne (0-1).</summary>
    private (string Text, float Confidence) Read(Mat prepared)
    {
        var png = prepared.ImEncode(".png");
        lock (_lock)
        {
            using var pix = Pix.LoadFromMemory(png);
            using var page = _engine.Process(pix);
            return (TextCleanup.Normalize(ReadWords(page)), page.GetMeanConfidence());
        }
    }

    /// <summary>
    /// Lit un masque de lettres (blanc sur noir) et note la lecture : somme des confiances des mots
    /// faits surtout de lettres. Sert à choisir la bonne couche de couleur pour un texte libre.
    /// </summary>
    public (string Text, double Score) ReadMask(Mat letterMask)
    {
        using var inverted = new Mat();
        Cv2.BitwiseNot(letterMask, inverted);
        // Lettres ramenées vers ~50 px de haut : Tesseract lit mieux, et bien plus vite sur les grands titres.
        var height = Analysis.FreeText.LetterHeight(letterMask, out _);
        var scale = height > 0 ? Math.Clamp(50 / height, 0.25, 2.0) : 1.0;
        using var scaled = Math.Abs(scale - 1) > 0.05
            ? inverted.Resize(new Size(), scale, scale, scale > 1 ? InterpolationFlags.Cubic : InterpolationFlags.Area)
            : inverted.Clone();
        using var padded = new Mat();
        Cv2.CopyMakeBorder(scaled, padded, 20, 20, 20, 20, BorderTypes.Constant, Scalar.All(255));
        var png = padded.ImEncode(".png");
        lock (_lock)
        {
            using var pix = Pix.LoadFromMemory(png);
            using var page = _engine.Process(pix);
            var sb = new System.Text.StringBuilder();
            double score = 0;
            using var iter = page.GetIterator();
            iter.Begin();
            do
            {
                if (iter.IsAtBeginningOf(PageIteratorLevel.TextLine) && sb.Length > 0) sb.Append('\n');
                var word = iter.GetText(PageIteratorLevel.Word)?.Trim();
                if (string.IsNullOrEmpty(word)) continue;
                var conf = iter.GetConfidence(PageIteratorLevel.Word);
                // Titres stylisés : la confiance varie beaucoup même quand la lecture est juste ;
                // on garde tout vrai mot (lettres surtout), on écarte les symboles isolés.
                if (!TextCleanup.KeepWord(word, conf, MinWordConfidence) && !(word.Count(char.IsLetter) >= 3 && word.Count(char.IsLetter) >= 0.6 * word.Length))
                    continue;
                sb.Append(word).Append(' ');
                // Seuls les vrais mots comptent : le bruit (« ere re ate ») ne doit pas faire gagner une couche.
                var letters = word.Count(char.IsLetter);
                if (letters >= 3 && letters >= 0.6 * word.Length && conf >= 45) score += conf * letters / 100.0;
                else if (conf < 40) score -= 0.5;
            } while (iter.Next(PageIteratorLevel.Word));
            return (TextCleanup.Normalize(sb.ToString()), score);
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
