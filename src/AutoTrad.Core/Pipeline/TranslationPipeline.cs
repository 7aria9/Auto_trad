using AutoTrad.Core.Detection;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;
using OpenCvSharp;
using SkiaSharp;

namespace AutoTrad.Core.Pipeline;

/// <summary>
/// Enchaîne les étapes : 1) détection des bulles + OCR, 2) traduction, 3) (validation par l'utilisateur),
/// 4) effacement du texte d'origine et écriture de la traduction.
/// </summary>
public sealed class TranslationPipeline(
    IBubbleDetector detector,
    IOcrEngine ocr,
    ITranslator translator,
    ITextEraser eraser,
    TextRenderer renderer) : IDisposable
{
    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    public ITranslator Translator { get; set; } = translator;

    /// <summary>Étape 1 : détecte les bulles et lit leur texte.</summary>
    public PageDocument Analyze(string imagePath)
    {
        using var image = LoadImage(imagePath);
        var page = new PageDocument { ImagePath = Path.GetFullPath(imagePath), Width = image.Width, Height = image.Height };

        foreach (var (box, confidence) in detector.Detect(image))
        {
            using var crop = new Mat(image, new Rect(box.X, box.Y, box.Width, box.Height));
            var text = ocr.Recognize(crop);
            if (text.Count(char.IsLetterOrDigit) < 2) continue; // bulle vide ou faux positif
            page.Bubbles.Add(new Bubble { Index = page.Bubbles.Count + 1, Bounds = box, Confidence = confidence, SourceText = text });
        }
        return page;
    }

    /// <summary>Étape 2 : traduit toutes les bulles de la page en un seul appel (contexte du dialogue).</summary>
    public async Task TranslateAsync(PageDocument page, TranslationOptions options, CancellationToken ct = default)
    {
        var bubbles = page.Bubbles.Where(b => !b.Skip && !string.IsNullOrWhiteSpace(b.SourceText)).ToList();
        if (bubbles.Count == 0) return;
        var translations = await Translator.TranslateAsync(bubbles.Select(b => b.SourceText).ToList(), options, ct);
        for (var i = 0; i < bubbles.Count; i++) bubbles[i].TranslatedText = translations[i];
    }

    /// <summary>Étape 4 : produit l'image finale (PNG) avec les traductions validées.</summary>
    public byte[] RenderPng(PageDocument page, bool onlyValidated = true)
    {
        using var image = LoadImage(page.ImagePath);
        var bubbles = page.Bubbles
            .Where(b => !b.Skip && !string.IsNullOrWhiteSpace(b.TranslatedText) && (b.Validated || !onlyValidated))
            .ToList();

        foreach (var b in bubbles) eraser.Erase(image, b.Bounds);

        using var bitmap = SKBitmap.Decode(image.ImEncode(".png"));
        using (var canvas = new SKCanvas(bitmap))
        {
            foreach (var b in bubbles) renderer.Draw(canvas, b.Bounds, b.TranslatedText);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public void RenderToFile(PageDocument page, string outputPath, bool onlyValidated = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        File.WriteAllBytes(outputPath, RenderPng(page, onlyValidated));
    }

    /// <summary>Liste les images d'un dossier (ou le fichier seul), triées dans l'ordre naturel des chapitres.</summary>
    public static List<string> ExpandInputs(IEnumerable<string> inputs)
    {
        var files = new List<string>();
        foreach (var input in inputs)
        {
            if (Directory.Exists(input))
                files.AddRange(Directory.EnumerateFiles(input)
                    .Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .OrderBy(f => NaturalKey(Path.GetFileName(f)), StringComparer.Ordinal));
            else if (File.Exists(input)) files.Add(input);
            else throw new FileNotFoundException($"Introuvable : {input}");
        }
        return files;
    }

    public void Dispose()
    {
        foreach (var part in new object[] { detector, ocr, Translator, eraser, renderer })
            (part as IDisposable)?.Dispose();
    }

    private static string NaturalKey(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, @"\d+", m => m.Value.PadLeft(10, '0'));

    /// <summary>Charge l'image en BGR (WebP compris), y compris avec des chemins non ASCII.</summary>
    private static Mat LoadImage(string path) =>
        Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
}
