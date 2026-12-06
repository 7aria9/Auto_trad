using System.Text.Json;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;

namespace AutoTrad.Core.Pipeline;

/// <summary>
/// Réglages lus dans <c>autotrad.settings.json</c> (à côté de l'exécutable ou dans le dossier courant).
/// Les clés d'API ne sont jamais stockées ici : variables d'environnement ANTHROPIC_API_KEY / DEEPL_API_KEY.
/// </summary>
public sealed class AppSettings
{
    public const string FileName = "autotrad.settings.json";

    /// <summary>claude | deepl | ollama | manual</summary>
    public string Translator { get; set; } = "claude";
    public string ClaudeModel { get; set; } = "claude-opus-5-5";
    public string ClaudeEffort { get; set; } = "medium";
    public string OllamaModel { get; set; } = "qwen2.5:14b";
    public string OllamaEndpoint { get; set; } = "http://localhost:11434";

    public string TessdataPath { get; set; } = "models/tessdata";
    public string OcrLanguage { get; set; } = "eng";
    /// <summary>Modèle YOLO ONNX de détection de bulles (optionnel : sinon détection par contours).</summary>
    public string? BubbleModelPath { get; set; } = "models/bubbles.onnx";
    public float DetectionConfidence { get; set; } = 0.35f;

    public TranslationOptions Translation { get; set; } = new();
    public TextStyle TextStyle { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static AppSettings Load(string? path = null)
    {
        path ??= new[] { Path.Combine(Environment.CurrentDirectory, FileName), Path.Combine(AppContext.BaseDirectory, FileName) }
            .FirstOrDefault(File.Exists);
        var settings = path is not null && File.Exists(path)
            ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions) ?? new()
            : new AppSettings();
        // Chemins relatifs au fichier de réglages, ou à l'exécutable.
        var baseDir = path is not null ? Path.GetDirectoryName(Path.GetFullPath(path))! : AppContext.BaseDirectory;
        settings.TessdataPath = Path.GetFullPath(settings.TessdataPath, baseDir);
        if (!string.IsNullOrWhiteSpace(settings.BubbleModelPath))
            settings.BubbleModelPath = Path.GetFullPath(settings.BubbleModelPath, baseDir);
        if (settings.TextStyle.FontPath is { Length: > 0 } font)
            settings.TextStyle.FontPath = Path.GetFullPath(font, baseDir);
        return settings;
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
}
