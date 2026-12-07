using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AutoTrad.Core.Translation;

/// <summary>Prompt et lecture de réponse partagés par les moteurs LLM (Claude, Ollama).</summary>
public static partial class LlmPrompt
{
    public static string System(TranslationOptions o) => Build(o, single: false);

    /// <summary>Prompt pour retraduire une seule bulle, avec toute la page et ses traductions actuelles en contexte.</summary>
    public static string SystemOne(TranslationOptions o) => Build(o, single: true);

    private static string Build(TranslationOptions o, bool single)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"You translate manhwa (webtoon) speech bubbles from {LanguageName(o.SourceLanguage)} to {LanguageName(o.TargetLanguage)}.");
        sb.AppendLine("The lines are the bubbles of one page, in reading order, so use them as context for each other.");
        sb.AppendLine("Write natural, spoken dialogue as a professional scanlation translator would: keep the tone, slang, insults and humour, and keep it short enough to fit in a speech bubble.");
        sb.AppendLine("The source text comes from OCR and is often in ALL CAPS: write the translation in normal sentence case, and silently fix obvious OCR mistakes.");
        sb.AppendLine("Keep character names, honorifics and sound effects as they are unless the glossary says otherwise.");
        if (o.Glossary.Count > 0)
        {
            sb.AppendLine("Glossary (always use these translations):");
            foreach (var (k, v) in o.Glossary) sb.AppendLine($"- {k} => {v}");
        }
        if (!string.IsNullOrWhiteSpace(o.Context)) sb.AppendLine($"Series context: {o.Context}");
        if (single)
        {
            sb.AppendLine("This time you are given the whole page, each line with its current translation (empty if it has none), and the number of ONE line to translate.");
            sb.AppendLine("Translate only that line, from its source text (ignore its current translation, which may be outdated), and stay consistent with the other translations: names, terms, tone, formal or informal address.");
            sb.AppendLine("Answer with only a JSON object of the form {\"translations\": [\"...\"]} containing exactly that one translation. No other text.");
        }
        else
            sb.AppendLine("Answer with only a JSON object of the form {\"translations\": [\"...\", \"...\"]} with exactly one translation per input line, in the same order. No other text.");
        return sb.ToString();
    }

    public static string User(IReadOnlyList<string> texts) =>
        JsonSerializer.Serialize(new { lines = texts });

    /// <summary>Message pour <see cref="SystemOne"/> : la page numérotée à partir de 1, et le numéro de la ligne à traduire.</summary>
    public static string UserOne(IReadOnlyList<string> texts, IReadOnlyList<string> translations, int index) =>
        JsonSerializer.Serialize(new
        {
            page = texts.Select((t, i) => new { n = i + 1, source = t, translation = i == index ? "" : translations[i] }),
            translate_line = index + 1,
        });

    /// <summary>Lit la réponse JSON du modèle, en tolérant un bloc ```json ou du texte autour.</summary>
    public static IReadOnlyList<string> ParseTranslations(string response, int expectedCount)
    {
        var start = response.IndexOf('{');
        var end = response.LastIndexOf('}');
        if (start < 0 || end <= start) throw new FormatException("Réponse du modèle sans JSON : " + response);

        using var doc = JsonDocument.Parse(response[start..(end + 1)]);
        if (!doc.RootElement.TryGetProperty("translations", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new FormatException("Réponse du modèle sans tableau \"translations\" : " + response);

        var list = arr.EnumerateArray().Select(e => e.GetString() ?? "").ToList();
        if (list.Count != expectedCount)
            throw new FormatException($"Le modèle a renvoyé {list.Count} traductions au lieu de {expectedCount}.");
        return list;
    }

    public static string LanguageName(string code) => code.ToUpperInvariant() switch
    {
        "EN" => "English",
        "FR" => "French",
        "ES" => "Spanish",
        "DE" => "German",
        "IT" => "Italian",
        "PT" => "Portuguese",
        "KO" => "Korean",
        "JA" => "Japanese",
        "ZH" => "Chinese",
        _ => code,
    };
}
