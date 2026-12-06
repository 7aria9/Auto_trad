using AutoTrad.Core.Detection;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;

namespace AutoTrad.Core.Pipeline;

/// <summary>Construit le pipeline à partir des réglages (autotrad.settings.json).</summary>
public static class PipelineFactory
{
    public static TranslationPipeline Create(AppSettings s) => new(
        CreateDetector(s),
        new TesseractOcrEngine(s.TessdataPath, s.OcrLanguage),
        CreateTranslator(s),
        new OpenCvTextEraser(),
        new TextRenderer(s.TextStyle));

    public static IBubbleDetector CreateDetector(AppSettings s) =>
        !string.IsNullOrWhiteSpace(s.BubbleModelPath) && File.Exists(s.BubbleModelPath)
            ? new YoloBubbleDetector(s.BubbleModelPath) { ConfidenceThreshold = s.DetectionConfidence }
            : new ContourBubbleDetector();

    public static ITranslator CreateTranslator(AppSettings s) => s.Translator.ToLowerInvariant() switch
    {
        "claude" => new ClaudeTranslator(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"), s.ClaudeModel, s.ClaudeEffort),
        "deepl" => new DeepLTranslator(Environment.GetEnvironmentVariable("DEEPL_API_KEY") ?? ""),
        "ollama" => new OllamaTranslator(s.OllamaModel, s.OllamaEndpoint),
        "manual" or "none" => new ManualTranslator(),
        _ => throw new ArgumentException($"Moteur de traduction inconnu : {s.Translator} (claude, deepl, ollama, manual)"),
    };
}
