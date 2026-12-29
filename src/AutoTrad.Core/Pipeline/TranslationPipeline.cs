using AutoTrad.Core.Analysis;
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
public sealed partial class TranslationPipeline(
    IBubbleDetector detector,
    IOcrEngine ocr,
    ITranslator translator,
    ITextEraser eraser,
    TextRenderer renderer) : IDisposable
{
    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    public ITranslator Translator { get; set; } = translator;

    /// <summary>Recherche optionnelle des textes hors bulles (titres, narration) pendant l'analyse.</summary>
    public IFreeTextFinder? FreeTextFinder { get; set; }

    /// <summary>LaMa, pour les bulles où il est choisi à la main ; null si son modèle est absent (OpenCV le remplace).</summary>
    public ITextEraser? LamaEraser { get; init; }
    private readonly ITextEraser _openCvEraser = new OpenCvTextEraser();
    private readonly ITextEraser _flatEraser = new FlatTextEraser();

    /// <summary>Étape 1 : détecte les bulles et lit leur texte.</summary>
    public PageDocument Analyze(string imagePath)
    {
        using var image = LoadImage(imagePath);
        var page = new PageDocument { ImagePath = Path.GetFullPath(imagePath), Width = image.Width, Height = image.Height };

        // Doubles bulles soudées (une seule zone blanche) : un cadre par bulle.
        var detected = detector.Detect(image);
        var detections = detected
            .SelectMany(d => DoubleBubble.Split(image, d.Box).Select(box => (Box: box, d.Confidence)))
            .ToList();
        var texts = new string?[detections.Count];
        var measures = new (double Weight, double Slant)?[detections.Count];
        // Lecture en parallèle (utile pour un OCR distant ; Tesseract se sérialise de lui-même).
        Parallel.For(0, detections.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var box = detections[i].Box;
            using var shape = BubbleShape.Analyze(image, box);
            // Bulles qui se chevauchent : les lignes de la voisine restent à la voisine.
            shape.ExcludeNeighbours(box, detections.Where((_, j) => j != i).Select(d => d.Box));
            if (shape.LetterCount < 2) return; // bulle vide ou faux positif
            using var crop = new Mat(image, new Rect(shape.Bounds.X, shape.Bounds.Y, shape.Bounds.Width, shape.Bounds.Height));
            texts[i] = ocr.Recognize(crop, shape.TextMask);
            measures[i] = TextStyleDetector.Measure(shape.TextMask, shape.LetterHeight);
        });

        for (var i = 0; i < detections.Count; i++)
        {
            var text = texts[i];
            if (text is null || text.Count(char.IsLetterOrDigit) < 2) continue;
            page.Bubbles.Add(new Bubble
            {
                Index = page.Bubbles.Count + 1, Bounds = detections[i].Box, Confidence = detections[i].Confidence, SourceText = text,
                TextWeight = measures[i]?.Weight ?? 0, TextSlant = measures[i]?.Slant ?? 0,
            });
        }
        if (FreeTextFinder is not null)
        {
            var splitBoxes = detected.Select(d => d.Box).Where(d => detections.All(x => x.Box != d)).ToList();
            foreach (var box in FreeTextFinder.Find(image))
            {
                var b = box.Clamp(image.Width, image.Height);
                if (b.Width < MinBubbleSize || b.Height < MinBubbleSize) continue;
                if (page.Bubbles.Any(x => x.Bounds.IoU(b) > 0.3 || Contains(x.Bounds, b))) continue; // déjà une bulle
                if (splitBoxes.Any(d => d.IoU(b) > 0.3)) continue; // double bulle déjà coupée, vue ici d'un seul tenant
                if (FreeText.LooksLikeBubble(image, b))
                {
                    // Bulle que le détecteur a manquée (un peu transparente, coupée par le bord…) : c'est une bulle, ou deux.
                    var boxes = DoubleBubble.Split(image, b);
                    var others = page.Bubbles.Select(x => x.Bounds).ToList();
                    foreach (var part in boxes)
                    {
                        var found = new Bubble { Bounds = part, Confidence = 1, Kind = BubbleKind.Bubble };
                        found.SourceText = ReadBubble(image, part, found, others.Concat(boxes.Where(o => o != part)));
                        if (found.SourceText.Count(char.IsLetter) >= 2) page.Bubbles.Add(found);
                    }
                    continue;
                }
                var bubble = new Bubble { Bounds = b, Confidence = 1, Kind = BubbleKind.FreeText };
                ReadFreeText(image, bubble.Bounds, bubble);
                if (bubble.SourceText.Count(char.IsLetter) >= 2) page.Bubbles.Add(bubble);
            }
            page.Renumber();
        }
        TextStyleDetector.Classify(page.Bubbles);
        return page;
    }

    /// <summary>
    /// Relit le texte de bulles dont le cadre a été corrigé à la main. Les cadres vides ou minuscules
    /// (sortis de l'image, par exemple) sont retirés de la page. Après l'appel, aucune de ces bulles
    /// n'est plus marquée « modifiée ».
    /// </summary>
    public void Reread(PageDocument page, IEnumerable<Bubble> bubbles)
    {
        using var image = LoadImage(page.ImagePath);
        var removed = new List<Bubble>();
        foreach (var bubble in bubbles.ToList())
        {
            var rotated = RotatedPatch.IsRotated(bubble.Angle);
            if (!rotated)
            {
                bubble.Angle = 0;
                bubble.Bounds = bubble.Bounds.Clamp(image.Width, image.Height);
            }
            var visible = RotatedPatch.BoundingBox(bubble.Bounds, bubble.Angle).Clamp(image.Width, image.Height);
            if (bubble.Bounds.Width < MinBubbleSize || bubble.Bounds.Height < MinBubbleSize
                || visible.Width < MinBubbleSize || visible.Height < MinBubbleSize)
            {
                removed.Add(bubble);
                continue;
            }
            // Cadre pivoté : on lit dans une vignette redressée, où le texte est horizontal.
            using var patch = rotated ? RotatedPatch.Extract(image, bubble.Bounds, bubble.Angle) : null;
            var source = patch?.Image ?? image;
            var box = patch?.Local ?? bubble.Bounds;
            if (bubble.Kind == BubbleKind.Auto)
                bubble.Kind = FreeText.LooksLikeBubble(source, box) ? BubbleKind.Bubble : BubbleKind.FreeText;
            else if (bubble.Kind == BubbleKind.FreeText && !bubble.KindChosen && FreeText.LooksLikeBubble(source, box))
            {
                // Cadre de texte libre trouvé à l'analyse, qui est en fait une bulle (bulle un peu transparente,
                // par exemple) : lu, effacé et écrit comme une bulle.
                bubble.Kind = BubbleKind.Bubble;
                bubble.TextChannel = null;
            }
            var previous = bubble.SourceText;
            string text;
            if (bubble.Kind == BubbleKind.FreeText)
            {
                ReadFreeText(source, box, bubble);
                text = bubble.SourceText;
            }
            else text = ReadBubble(source, box, bubble, patch is null ? NeighbourBoxes(page, bubble) : null);
            bubble.SourceText = previous;
            if (text != bubble.SourceText)
            {
                bubble.SourceText = text;
                bubble.TranslatedText = "";
                bubble.Validated = false;
            }
            bubble.Edited = false;
        }
        if (removed.Count > 0)
        {
            page.Bubbles.RemoveAll(removed.Contains);
            page.Renumber();
        }
        TextStyleDetector.Classify(page.Bubbles);
    }

    /// <summary>Lit le texte d'une bulle (fond clair) et mesure le style des lettres.</summary>
    private string ReadBubble(Mat source, Box box, Bubble bubble, IEnumerable<Box>? neighbours)
    {
        using var shape = BubbleShape.Analyze(source, box);
        if (neighbours is not null) shape.ExcludeNeighbours(box, neighbours);
        using var crop = new Mat(source, new Rect(shape.Bounds.X, shape.Bounds.Y, shape.Bounds.Width, shape.Bounds.Height));
        var text = shape.LetterCount == 0 ? "" : ocr.Recognize(crop, shape.TextMask);
        var measure = TextStyleDetector.Measure(shape.TextMask, shape.LetterHeight);
        bubble.TextWeight = measure?.Weight ?? 0;
        bubble.TextSlant = measure?.Slant ?? 0;
        return text;
    }

    /// <summary>
    /// Lit un texte libre : choisit la couche de couleur qui isole le mieux les lettres (avec Tesseract,
    /// celle qui se lit le mieux), puis lit le texte. Renseigne SourceText, TextChannel et le style.
    /// </summary>
    private void ReadFreeText(Mat image, Box frame, Bubble bubble)
    {
        var b = FreeText.AnalysisBox(frame, image.Width, image.Height);
        using var roi = new Mat(image, new Rect(b.X, b.Y, b.Width, b.Height));
        string text;
        Mat mask;
        string channel;
        if (ocr is TesseractOcrEngine tesseract)
        {
            var reads = new Dictionary<Mat, string>();
            (channel, mask) = FreeText.BestMask(roi, m =>
            {
                var (t, score) = tesseract.ReadMask(m);
                reads[m] = t;
                return score;
            });
            text = reads.TryGetValue(mask, out var t) ? t : tesseract.ReadMask(mask).Text;
        }
        else
        {
            (channel, mask) = FreeText.BestMask(roi);
            text = ocr.Recognize(roi); // PaddleOCR et Claude lisent l'image en couleur directement
        }
        using (mask)
        {
            bubble.TextChannel = channel;
            bubble.SourceText = TextCleanup.TrimQuotes(text);
            var measure = TextStyleDetector.Measure(mask, FreeText.LetterHeight(mask, out _));
            bubble.TextWeight = measure?.Weight ?? 0;
            bubble.TextSlant = measure?.Slant ?? 0;
        }
    }

    /// <summary>Cadres (redressés) des autres bulles de la page, pour <see cref="BubbleShape.ExcludeNeighbours"/>.</summary>
    private static IEnumerable<Box> NeighbourBoxes(PageDocument page, Bubble bubble) =>
        page.Bubbles.Where(o => o != bubble).Select(o => RotatedPatch.BoundingBox(o.Bounds, o.Angle));

    private static bool Contains(Box outer, Box inner) =>
        inner.X >= outer.X && inner.Y >= outer.Y && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;

    /// <summary>Taille minimale (px) d'un cadre de bulle.</summary>
    public const int MinBubbleSize = 12;

    /// <summary>Une page a-t-elle des bulles encore sans traduction ?</summary>
    public static bool NeedsTranslation(PageDocument page) =>
        page.Bubbles.Any(b => !b.Skip && !string.IsNullOrWhiteSpace(b.SourceText) && string.IsNullOrWhiteSpace(b.TranslatedText));

    /// <summary>
    /// Étape 2 : traduit les bulles de la page en un seul appel (tout le dialogue est envoyé pour le contexte).
    /// <paramref name="onlyMissing"/> : ne remplace que les traductions vides (les corrections faites à la main sont gardées).
    /// </summary>
    public async Task TranslateAsync(PageDocument page, TranslationOptions options, CancellationToken ct = default, bool onlyMissing = false)
    {
        var bubbles = page.Bubbles.Where(b => !b.Skip && !string.IsNullOrWhiteSpace(b.SourceText)).ToList();
        if (bubbles.Count == 0) return;
        if (onlyMissing && !bubbles.Any(b => string.IsNullOrWhiteSpace(b.TranslatedText))) return;
        var translations = await Translator.TranslateAsync(bubbles.Select(b => b.SourceText).ToList(), options, ct);
        for (var i = 0; i < bubbles.Count; i++)
            if (!onlyMissing || string.IsNullOrWhiteSpace(bubbles[i].TranslatedText))
                bubbles[i].TranslatedText = translations[i];
    }

    /// <summary>
    /// Traduit une seule bulle (texte modifié après la traduction, bulle oubliée…) ; les autres bulles ne changent pas
    /// mais sont envoyées comme contexte, avec leurs traductions actuelles, quand le moteur sait s'en servir.
    /// La bulle repasse « non validée ». Retourne false si le moteur n'a rien proposé (moteur manuel) : rien n'est modifié.
    /// </summary>
    public async Task<bool> TranslateBubbleAsync(PageDocument page, Bubble bubble, TranslationOptions options, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(bubble.SourceText))
            throw new InvalidOperationException($"La bulle {bubble.Index} n'a pas de texte d'origine : relisez-la ou saisissez son texte.");
        var bubbles = page.Bubbles.Where(b => b == bubble || (!b.Skip && !string.IsNullOrWhiteSpace(b.SourceText))).ToList();
        var index = bubbles.IndexOf(bubble);
        if (index < 0) throw new ArgumentException("Cette bulle n'appartient pas à la page.", nameof(bubble));
        var text = await Translator.TranslateOneAsync(bubbles.Select(b => b.SourceText).ToList(),
                                                      bubbles.Select(b => b.TranslatedText ?? "").ToList(), index, options, ct);
        if (string.IsNullOrWhiteSpace(text)) return false;
        bubble.TranslatedText = text.Trim();
        bubble.Validated = false;
        return true;
    }

    private readonly EraseCache _eraseCache = new();

    /// <summary>
    /// Étape 4 : produit l'image finale (PNG) avec les traductions validées.
    /// <paramref name="progress"/> reçoit l'avancement bulle par bulle ; <paramref name="cancellationToken"/> arrête le rendu
    /// entre deux bulles (<see cref="OperationCanceledException"/>).
    /// </summary>
    public byte[] RenderPng(PageDocument page, bool onlyValidated = true,
        IProgress<RenderProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var image = LoadImage(page.ImagePath);
        var bubbles = page.Bubbles
            .Where(b => !b.Skip && !string.IsNullOrWhiteSpace(b.TranslatedText) && (b.Validated || !onlyValidated))
            .ToList();
        var stamp = File.GetLastWriteTimeUtc(page.ImagePath).Ticks;

        // Cadres pivotés : vignettes redressées, extraites de l'image d'origine avant tout effacement.
        var patches = bubbles.Select(b => RotatedPatch.IsRotated(b.Angle) ? RotatedPatch.Extract(image, b.Bounds, b.Angle) : null).ToList();
        // Formes calculées sur l'image d'origine (ou la vignette), avant tout effacement.
        var shapes = bubbles.Select((b, i) => RenderShape(page, b, patches[i], image)).ToList();
        try
        {
            for (var i = 0; i < bubbles.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new RenderProgress($"Effacement bulle {i + 1}/{bubbles.Count}", i, bubbles.Count));
                var b = bubbles[i];
                var key = EraseKey(page, stamp, b);
                if (_eraseCache.TryApply(key, image)) continue;

                // Zone que l'effacement peut toucher, gardée avant pour ne mémoriser que ce qui change.
                var area = EraseArea(patches[i], shapes[i], image);
                if (area.Width <= 0 || area.Height <= 0) continue;
                using var before = new Mat(image, area).Clone();
                Erase(image, patches[i], shapes[i], b.Eraser);
                _eraseCache.Store(key, image, area, before);
            }
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new RenderProgress("Écriture des traductions", bubbles.Count, bubbles.Count));

            using var bitmap = SKBitmap.Decode(image.ImEncode(".png"));
            using (var canvas = new SKCanvas(bitmap))
            {
                for (var i = 0; i < bubbles.Count; i++)
                    DrawTranslation(canvas, bubbles[i], patches[i], shapes[i]);
            }
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
        finally
        {
            foreach (var shape in shapes) shape.Dispose();
            foreach (var patch in patches) patch?.Dispose();
        }
    }

    /// <summary>Forme d'une bulle pour le rendu, calculée sur l'image d'origine (ou la vignette redressée), avant tout effacement.</summary>
    private static BubbleShape RenderShape(PageDocument page, Bubble b, RotatedPatch? patch, Mat image)
    {
        var source = patch?.Image ?? image;
        var box = patch?.Local ?? b.Bounds;
        if (b.Kind == BubbleKind.FreeText) return BubbleShape.AnalyzeFree(source, box, b.TextChannel);
        var shape = BubbleShape.Analyze(source, box);
        // Sans ça, effacer une bulle effacerait aussi la fin du texte d'une voisine qui la chevauche.
        if (patch is null)
        {
            shape.ExcludeNeighbours(box, NeighbourBoxes(page, b));
            shape.KeepOwnSide(box, page.Bubbles
                .Where(o => o != b && !o.Skip && o.Kind == BubbleKind.Bubble && !RotatedPatch.IsRotated(o.Angle))
                .Select(o => o.Bounds));
        }
        return shape;
    }

    /// <summary>
    /// Clé de l'effacement d'une bulle : il ne dépend que de l'image, du cadre et des cadres voisins qui le touchent
    /// (bulles qui se chevauchent) et de la méthode choisie, pas de la traduction.
    /// </summary>
    private static string EraseKey(PageDocument page, long stamp, Bubble b)
    {
        var own = RotatedPatch.BoundingBox(b.Bounds, b.Angle);
        var neighbours = string.Join(";", page.Bubbles
            .Where(o => o != b)
            .Select(o => RotatedPatch.BoundingBox(o.Bounds, o.Angle))
            .Where(o => o.X < own.Right && own.X < o.Right && o.Y < own.Bottom && own.Y < o.Bottom)
            .Select(o => o.ToString()));
        return FormattableString.Invariant($"{page.ImagePath}|{stamp}|{b.Bounds}|{b.Angle:R}|{b.Kind}|{b.TextChannel}|{b.Eraser}|{neighbours}");
    }

    /// <summary>Zone de l'image que l'effacement d'une bulle peut toucher.</summary>
    private static Rect EraseArea(RotatedPatch? patch, BubbleShape shape, Mat image)
    {
        var touched = patch is not null ? patch.ImageArea(image.Width, image.Height) : shape.Bounds.Clamp(image.Width, image.Height);
        return new Rect(touched.X, touched.Y, touched.Width, touched.Height);
    }

    /// <summary>Efface le texte d'origine d'une bulle dans <paramref name="image"/>.</summary>
    private void Erase(Mat image, RotatedPatch? patch, BubbleShape shape, EraseMethod method)
    {
        var target = patch?.Image ?? image;
        switch (method)
        {
            case EraseMethod.Flat: _flatEraser.Erase(target, shape); break;
            case EraseMethod.Lama: (LamaEraser ?? _openCvEraser).Rebuild(target, shape); break;
            case EraseMethod.OpenCv: _openCvEraser.Rebuild(target, shape); break;
            default: eraser.Erase(target, shape); break;
        }
        patch?.PasteChanges(image);
    }

    /// <summary>Écrit la traduction d'une bulle ; cadre pivoté : écrite dans le repère du cadre, puis tournée du même angle.</summary>
    private void DrawTranslation(SKCanvas canvas, Bubble b, RotatedPatch? patch, BubbleShape shape)
    {
        if (patch is null)
        {
            b.RenderedFontSize = renderer.Draw(canvas, b.Bounds, b.TranslatedText, shape, b.EffectiveStyle, b.SourceText, b.Outline, b.Font, b.Vertical, b.Horizontal,
                b.FontFamily, b.FontSize);
            return;
        }
        canvas.Save();
        canvas.Translate((float)patch.Center.X, (float)patch.Center.Y);
        canvas.RotateDegrees((float)patch.Angle);
        canvas.Translate(-patch.Image.Width / 2f, -patch.Image.Height / 2f);
        b.RenderedFontSize = renderer.Draw(canvas, patch.Local, b.TranslatedText, shape, b.EffectiveStyle, b.SourceText, b.Outline, b.Font, b.Vertical, b.Horizontal,
            b.FontFamily, b.FontSize);
        canvas.Restore();
    }

    public void RenderToFile(PageDocument page, string outputPath, bool onlyValidated = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        File.WriteAllBytes(outputPath, RenderPng(page, onlyValidated));
    }

    /// <summary>
    /// Exporte une page dans un dossier. Page fusionnée : recoupée en images aux noms et tailles d'origine
    /// (01.png, 02.png…). Image seule : nom d'origine en .png. Retourne les fichiers écrits.
    /// </summary>
    public List<string> Export(PageDocument page, string outputFolder, bool onlyValidated = true,
        IProgress<RenderProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(outputFolder);
        var png = RenderPng(page, onlyValidated, progress, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var written = new List<string>();
        if (page.SourceArchive is { } archive && page.Parts is { Count: > 0 })
        {
            // Chapitre ouvert depuis un .cbz : on recrée un .cbz traduit, mêmes noms, même ordre.
            var file = Path.Combine(outputFolder, CbzArchive.TranslatedName(archive));
            CbzArchive.Write(file, PageStitcher.Split(page, png, keepFormat: true)
                .Select(s => (s.Part.EntryName ?? Path.GetFileName(s.Part.ImagePath), s.Data)));
            written.Add(file);
        }
        else if (page.Parts is { Count: > 0 })
        {
            foreach (var (part, data) in PageStitcher.Split(page, png))
            {
                var file = Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(part.ImagePath) + ".png");
                File.WriteAllBytes(file, data);
                written.Add(file);
            }
        }
        else
        {
            var file = Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(page.ImagePath) + ".png");
            File.WriteAllBytes(file, png);
            written.Add(file);
        }
        return written;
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
        if (LamaEraser != eraser) (LamaEraser as IDisposable)?.Dispose();
        _eraseCache.Dispose();
        DisposePreviews();
    }

    internal static string NaturalKey(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, @"\d+", m => m.Value.PadLeft(10, '0'));

    /// <summary>Charge l'image en BGR (WebP compris), y compris avec des chemins non ASCII.</summary>
    private static Mat LoadImage(string path) =>
        Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
}
