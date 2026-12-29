using AutoTrad.Core.Detection;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;

namespace AutoTrad.Core.Pipeline;

/// <summary>Construit le pipeline à partir des réglages (autotrad.settings.json).</summary>
public static class PipelineFactory
{
    public static TranslationPipeline Create(AppSettings s)
    {
        var eraser = CreateEraser(s);
        return new TranslationPipeline(CreateDetector(s), CreateOcr(s), CreateTranslatorOrPlaceholder(s), eraser, CreateRenderer(s))
        {
            FreeTextFinder = s.FindFreeText && SecretStore.Get(SecretStore.AnthropicKey) is { } key
                ? new ClaudeFreeTextFinder(key, s.ClaudeModel)
                : null,
            // Pour les bulles où LaMa est choisi à la main ; le modèle n'est chargé qu'au premier usage.
            LamaEraser = eraser as LamaTextEraser ?? CreateLama(s),
        };
    }

    /// <summary>LaMa si choisi et si son modèle est là ; sinon l'inpainting OpenCV.</summary>
    public static ITextEraser CreateEraser(AppSettings s) =>
        (s.Eraser.Equals("lama", StringComparison.OrdinalIgnoreCase) ? CreateLama(s) : null) ?? (ITextEraser)new OpenCvTextEraser();

    private static LamaTextEraser? CreateLama(AppSettings s) =>
        LamaTextEraser.ModelExists(s.ResolvedLamaModelPath)
            ? new LamaTextEraser(Path.Combine(s.ResolvedLamaModelPath, LamaTextEraser.ModelFile))
            : null;

    public static TextRenderer CreateRenderer(AppSettings s) =>
        new(WithResolvedFont(s), FontFolders(s));

    /// <summary>Dossiers de polices : « fonts » à côté de l'exe et %APPDATA%\AutoTrad\fonts.</summary>
    public static IReadOnlyList<string> FontFolders(AppSettings s) =>
        FontLibrary.DefaultFolders(s.BaseDirectory, AppSettings.UserDirectory);

    /// <summary>Familles de police proposées dans la fiche d'une bulle.</summary>
    public static IReadOnlyList<string> AvailableFonts(AppSettings s) =>
        FontLibrary.AvailableFamilies(FontFolders(s), WithResolvedFont(s).FontPath);

    /// <summary>La famille choisie est-elle trouvée, et quelle police sert pour chaque variante ?</summary>
    public static (bool Found, string Description) FontStatus(AppSettings s)
    {
        using var fonts = new FontLibrary(WithResolvedFont(s), FontFolders(s));
        return (fonts.HasPrimaryFamily, fonts.Describe());
    }

    /// <summary>La police des titres (textes libres) est-elle trouvée, et quelle police sert pour chaque variante ?</summary>
    public static (bool Found, string Description) TitleFontStatus(AppSettings s)
    {
        using var fonts = new FontLibrary(TextRenderer.TitleStyle(s.TextStyle), FontFolders(s));
        return (fonts.HasPrimaryFamily, fonts.Describe());
    }

    public static IOcrEngine CreateOcr(AppSettings s)
    {
        if (s.OcrEngine.Equals("claude", StringComparison.OrdinalIgnoreCase))
            return new ClaudeVisionOcr(
                SecretStore.Get(SecretStore.AnthropicKey)
                    ?? throw new InvalidOperationException("La lecture par Claude nécessite la clé Claude : renseignez-la dans Options."),
                s.ClaudeModel);

        // PaddleOCR si ses modèles sont là ; sinon Tesseract (toujours livré) prend le relais.
        if (s.OcrEngine.Equals("paddleocr", StringComparison.OrdinalIgnoreCase) && PaddleOcrEngine.ModelsExist(s.ResolvedPaddleModelPath))
            return new PaddleOcrEngine(s.ResolvedPaddleModelPath);

        var tessdata = s.ResolvedTessdataPath;
        if (!File.Exists(Path.Combine(tessdata, s.OcrLanguage + ".traineddata")))
            throw new FileNotFoundException(
                $"Données d'OCR introuvables : {Path.Combine(tessdata, s.OcrLanguage + ".traineddata")}. " +
                "Vérifiez le dossier « tessdata » dans Options.");
        return new TesseractOcrEngine(tessdata, s.OcrLanguage);
    }

    public static IBubbleDetector CreateDetector(AppSettings s) =>
        s.ResolvedBubbleModelPath is { } model && File.Exists(model)
            ? new YoloBubbleDetector(model) { ConfidenceThreshold = s.DetectionConfidence }
            : new ContourBubbleDetector();

    private static TextStyle WithResolvedFont(AppSettings s)
    {
        var style = s.Clone().TextStyle;
        style.FontPath = s.ResolvedFontPath;
        return style;
    }

    /// <summary>
    /// Sans clé, on peut quand même analyser, relire et exporter : l'erreur n'apparaît qu'au moment de traduire.
    /// </summary>
    public static ITranslator CreateTranslatorOrPlaceholder(AppSettings s)
    {
        try { return CreateTranslator(s); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { return new UnavailableTranslator(ex.Message); }
    }

    public static ITranslator CreateTranslator(AppSettings s) => s.Translator.ToLowerInvariant() switch
    {
        "claude" => new ClaudeTranslator(
            SecretStore.Get(SecretStore.AnthropicKey)
                ?? throw new InvalidOperationException("Clé d'API Claude manquante : renseignez-la dans Options."),
            s.ClaudeModel, s.ClaudeEffort),
        "deepl" => new DeepLTranslator(
            SecretStore.Get(SecretStore.DeepLKey)
                ?? throw new InvalidOperationException("Clé d'API DeepL manquante : renseignez-la dans Options.")),
        "ollama" => new OllamaTranslator(s.OllamaModel, s.OllamaEndpoint),
        "manual" or "none" => new ManualTranslator(),
        _ => throw new ArgumentException($"Moteur de traduction inconnu : {s.Translator} (claude, deepl, ollama, manual)"),
    };
}
