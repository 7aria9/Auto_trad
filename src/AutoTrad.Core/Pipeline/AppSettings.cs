using System.Text.Json;
using System.Text.Json.Serialization;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;

namespace AutoTrad.Core.Pipeline;

/// <summary>
/// Réglages de l'application.
/// Ordre de chargement : fichier passé explicitement, sinon réglages de l'utilisateur
/// (%APPDATA%\AutoTrad\autotrad.settings.json, enregistrés par l'appli), sinon réglages par défaut
/// livrés à côté de l'exécutable. Les clés d'API ne sont jamais écrites ici : voir <see cref="SecretStore"/>.
/// </summary>
public sealed class AppSettings
{
    public const string FileName = "autotrad.settings.json";

    /// <summary>Dossier des réglages de l'utilisateur (survit aux mises à jour de l'exe).</summary>
    public static string UserDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AutoTrad");

    public static string UserSettingsPath => Path.Combine(UserDirectory, FileName);

    /// <summary>claude | deepl | ollama | manual</summary>
    public string Translator { get; set; } = "claude";
    public string ClaudeModel { get; set; } = "claude-opus-5-5";
    public string ClaudeEffort { get; set; } = "medium";
    public string OllamaModel { get; set; } = "qwen2.5:14b";
    public string OllamaEndpoint { get; set; } = "http://localhost:11434";

    /// <summary>Chemins absolus, ou relatifs au dossier de l'exécutable.</summary>
    public string TessdataPath { get; set; } = "models/tessdata";
    public string OcrLanguage { get; set; } = "eng";
    /// <summary>
    /// paddleocr (local, gratuit, le plus fiable en local) | tesseract (local, gratuit) |
    /// claude (vision : payant, nécessite la clé Claude)
    /// </summary>
    public string OcrEngine { get; set; } = "paddleocr";
    /// <summary>Dossier des modèles PaddleOCR (det.onnx et rec.onnx).</summary>
    public string PaddleModelPath { get; set; } = "models/paddleocr";
    /// <summary>
    /// Effacement des lettres d'origine : lama (IA locale, redessine les fonds dessinés et dégradés ; recommandé) |
    /// opencv (inpainting classique, instantané mais flou sur les fonds non unis). Fond uni : toujours repeint à la couleur du fond.
    /// </summary>
    public string Eraser { get; set; } = "lama";
    /// <summary>Dossier du modèle LaMa (lama.onnx).</summary>
    public string LamaModelPath { get; set; } = "models/lama";
    /// <summary>Version du format des réglages, pour faire évoluer les anciens fichiers (0 = avant décembre 2026).</summary>
    public int SettingsVersion { get; set; }
    public const int CurrentSettingsVersion = 1;
    /// <summary>Modèle YOLO ONNX de détection de bulles (optionnel : sinon détection par contours).</summary>
    public string? BubbleModelPath { get; set; } = "models/bubbles.onnx";
    public float DetectionConfidence { get; set; } = 0.35f;
    /// <summary>Chercher aussi les textes hors bulles (titres…) avec Claude pendant l'analyse : une requête payante par page.</summary>
    public bool FindFreeText { get; set; }

    public TranslationOptions Translation { get; set; } = new();
    public TextStyle TextStyle { get; set; } = new();

    /// <summary>Dernier dossier ouvert, pour reprendre au même endroit.</summary>
    public string? LastFolder { get; set; }
    /// <summary>Thème de l'appli : dark | light.</summary>
    public string Theme { get; set; } = "dark";

    /// <summary>Dossier servant de base aux chemins relatifs (celui de l'exécutable par défaut).</summary>
    [JsonIgnore] public string BaseDirectory { get; set; } = AppContext.BaseDirectory;

    public string Resolve(string path) => Path.GetFullPath(path, BaseDirectory);
    [JsonIgnore] public string ResolvedTessdataPath => Resolve(TessdataPath);
    [JsonIgnore] public string ResolvedPaddleModelPath => Resolve(PaddleModelPath);
    [JsonIgnore] public string ResolvedLamaModelPath => Resolve(LamaModelPath);
    [JsonIgnore] public string? ResolvedBubbleModelPath => string.IsNullOrWhiteSpace(BubbleModelPath) ? null : Resolve(BubbleModelPath);
    [JsonIgnore] public string? ResolvedFontPath => string.IsNullOrWhiteSpace(TextStyle.FontPath) ? null : Resolve(TextStyle.FontPath);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AppSettings Load(string? path = null)
    {
        path ??= new[]
        {
            UserSettingsPath,
            Path.Combine(Environment.CurrentDirectory, FileName),
            Path.Combine(AppContext.BaseDirectory, FileName),
        }.FirstOrDefault(File.Exists);

        AppSettings? settings = null;
        if (path is not null && File.Exists(path))
        {
            try { settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions); }
            catch (JsonException) { /* fichier abîmé : on repart des valeurs par défaut */ }
        }
        settings ??= new AppSettings { SettingsVersion = CurrentSettingsVersion };
        settings.Translation ??= new();
        settings.TextStyle ??= new();
        settings.TextStyle.FallbackFamilies ??= new();
        if (string.IsNullOrWhiteSpace(settings.Eraser)) settings.Eraser = "lama";
        if (string.IsNullOrWhiteSpace(settings.LamaModelPath)) settings.LamaModelPath = "models/lama";
        // Ancienne police par défaut : on passe aux polices Komika (Comic Sans reste en secours).
        if (settings.TextStyle.FontFamily is null or "" or "Comic Sans MS") settings.TextStyle.FontFamily = TextStyle.DefaultFamily;
        if (settings.SettingsVersion < 1)
        {
            // Tesseract était le seul OCR local (et le choix par défaut) : on passe à PaddleOCR, bien plus fiable.
            if (settings.OcrEngine is null or "" or "tesseract") settings.OcrEngine = "paddleocr";
            settings.PaddleModelPath ??= "models/paddleocr";
            settings.SettingsVersion = CurrentSettingsVersion;
        }
        return settings;
    }

    /// <summary>Enregistre dans les réglages de l'utilisateur (ou au chemin indiqué).</summary>
    public void Save(string? path = null)
    {
        path ??= UserSettingsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public AppSettings Clone()
    {
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;
        copy.BaseDirectory = BaseDirectory;
        return copy;
    }
}
