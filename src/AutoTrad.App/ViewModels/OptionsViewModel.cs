using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Translation;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoTrad.App.ViewModels;

/// <summary>Fenêtre Options : travaille sur une copie des réglages, appliquée seulement à l'enregistrement.</summary>
public sealed partial class OptionsViewModel : ObservableObject
{
    public OptionsViewModel(AppSettings current)
    {
        Settings = current.Clone();
        _claudeKey = SecretStore.GetStored(SecretStore.AnthropicKey);
        _deepLKey = SecretStore.GetStored(SecretStore.DeepLKey);
        _glossaryText = string.Join(Environment.NewLine, Settings.Translation.Glossary.Select(kv => $"{kv.Key} = {kv.Value}"));
    }

    public AppSettings Settings { get; }

    public string[] Translators { get; } = ["claude", "deepl", "ollama", "manual"];
    public string[] Efforts { get; } = ["low", "medium", "high"];
    public string[] OcrEngines { get; } = ["paddleocr", "tesseract", "claude"];
    public string OcrEngine { get => Settings.OcrEngine; set => Settings.OcrEngine = value; }
    public string[] Erasers { get; } = ["lama", "opencv"];
    public string Eraser { get => Settings.Eraser; set => Settings.Eraser = value; }

    [ObservableProperty] private string _claudeKey;
    [ObservableProperty] private string _deepLKey;
    [ObservableProperty] private string _glossaryText;
    [ObservableProperty] private bool _showKeys;


    public string ClaudeKeyHint => SecretStore.IsFromEnvironment(SecretStore.AnthropicKey)
        ? "Vide : la variable d'environnement ANTHROPIC_API_KEY est utilisée." : "Clé sur console.anthropic.com";
    public string DeepLKeyHint => SecretStore.IsFromEnvironment(SecretStore.DeepLKey)
        ? "Vide : la variable d'environnement DEEPL_API_KEY est utilisée." : "Clé gratuite sur deepl.com/pro-api (se termine par :fx)";

    // Propriétés « à plat » pour les champs liés au modèle de réglages.
    public string Translator { get => Settings.Translator; set => Settings.Translator = value; }
    public string SourceLanguage { get => Settings.Translation.SourceLanguage; set => Settings.Translation.SourceLanguage = value.Trim().ToUpperInvariant(); }
    public string TargetLanguage { get => Settings.Translation.TargetLanguage; set => Settings.Translation.TargetLanguage = value.Trim().ToUpperInvariant(); }
    public string ClaudeModel { get => Settings.ClaudeModel; set => Settings.ClaudeModel = value.Trim(); }
    public string ClaudeEffort { get => Settings.ClaudeEffort; set => Settings.ClaudeEffort = value; }
    public string OllamaEndpoint { get => Settings.OllamaEndpoint; set => Settings.OllamaEndpoint = value.Trim(); }
    public string OllamaModel { get => Settings.OllamaModel; set => Settings.OllamaModel = value.Trim(); }
    public string? Context { get => Settings.Translation.Context; set => Settings.Translation.Context = value; }

    public string TessdataPath { get => Settings.TessdataPath; set { Settings.TessdataPath = value; OnPropertyChanged(); } }
    public string? BubbleModelPath { get => Settings.BubbleModelPath; set { Settings.BubbleModelPath = value; OnPropertyChanged(); } }
    public bool FindFreeText { get => Settings.FindFreeText; set => Settings.FindFreeText = value; }
    public double DetectionConfidence { get => Settings.DetectionConfidence; set => Settings.DetectionConfidence = (float)value; }

    public string? FontPath { get => Settings.TextStyle.FontPath; set { Settings.TextStyle.FontPath = value; OnPropertyChanged(); OnPropertyChanged(nameof(FontStatus)); } }
    public string FontFamily
    {
        get => Settings.TextStyle.FontFamily;
        set { Settings.TextStyle.FontFamily = value.Trim(); OnPropertyChanged(nameof(FontStatus)); }
    }

    /// <summary>Police trouvée pour chaque variante (normal, gras, italique, gras italique).</summary>
    public string FontStatus
    {
        get
        {
            var (found, description) = PipelineFactory.FontStatus(Settings);
            return (found ? "✓ " : $"✗ « {Settings.TextStyle.FontFamily} » introuvable, police de secours. ") + description;
        }
    }

    public string TitleFontFamily
    {
        get => Settings.TextStyle.TitleFontFamily;
        set { Settings.TextStyle.TitleFontFamily = value.Trim(); OnPropertyChanged(nameof(TitleFontStatus)); }
    }

    public string TitleFontStatus
    {
        get
        {
            var (found, description) = PipelineFactory.TitleFontStatus(Settings);
            return (found ? "✓ " : $"✗ « {Settings.TextStyle.TitleFontFamily} » introuvable, police de secours. ") + description;
        }
    }

    /// <summary>Police par défaut des textes libres : 0 = police des titres, 1 = police des bulles.</summary>
    public static string[] FreeTextFontChoices { get; } = ["Police des titres", "Police des bulles"];

    public int FreeTextFontIndex
    {
        get => Settings.TextStyle.FreeTextFont == TextFont.Bubble ? 1 : 0;
        set { if (value >= 0) Settings.TextStyle.FreeTextFont = value == 1 ? TextFont.Bubble : TextFont.Title; }
    }

    /// <summary>Dossier où déposer les polices (conservé lors des mises à jour de l'exe).</summary>
    public string UserFontFolder => PipelineFactory.FontFolders(Settings)[1];
    public bool UpperCase { get => Settings.TextStyle.UpperCase; set => Settings.TextStyle.UpperCase = value; }
    public double MinFontSize { get => Settings.TextStyle.MinFontSize; set => Settings.TextStyle.MinFontSize = (float)value; }
    public double MaxFontSize { get => Settings.TextStyle.MaxFontSize; set => Settings.TextStyle.MaxFontSize = (float)value; }
    public double StrokeWidth { get => Settings.TextStyle.StrokeWidth; set => Settings.TextStyle.StrokeWidth = (float)value; }

    public string TessdataStatus => File.Exists(Path.Combine(Settings.ResolvedTessdataPath, Settings.OcrLanguage + ".traineddata"))
        ? "✓ Données d'OCR trouvées" : "✗ eng.traineddata introuvable dans ce dossier";
    public string PaddleStatus => PaddleOcrEngine.ModelsExist(Settings.ResolvedPaddleModelPath)
        ? "✓ Modèles PaddleOCR trouvés" : "✗ Modèles PaddleOCR introuvables (models/paddleocr) : Tesseract est utilisé à la place";
    public string LamaStatus => LamaTextEraser.ModelExists(Settings.ResolvedLamaModelPath)
        ? "✓ Modèle LaMa trouvé" : "✗ Modèle LaMa introuvable (models/lama/lama.onnx) : l'inpainting OpenCV est utilisé à la place";
    public string ModelStatus => Settings.ResolvedBubbleModelPath is { } m && File.Exists(m)
        ? "✓ Modèle trouvé : détection YOLO" : "Aucun modèle : détection par contours (bulles blanches)";


    /// <summary>Écrit les réglages et les clés sur le disque. Retourne les nouveaux réglages.</summary>
    public AppSettings Save()
    {
        Settings.Translation.Glossary = TranslationOptions.ParseGlossary(GlossaryText);
        Settings.Save();
        SecretStore.Set(SecretStore.AnthropicKey, ClaudeKey);
        SecretStore.Set(SecretStore.DeepLKey, DeepLKey);
        return Settings;
    }

    public void RefreshStatuses()
    {
        OnPropertyChanged(nameof(TessdataStatus));
        OnPropertyChanged(nameof(PaddleStatus));
        OnPropertyChanged(nameof(LamaStatus));
        OnPropertyChanged(nameof(ModelStatus));
        OnPropertyChanged(nameof(FontStatus));
        OnPropertyChanged(nameof(TitleFontStatus));
    }
}
