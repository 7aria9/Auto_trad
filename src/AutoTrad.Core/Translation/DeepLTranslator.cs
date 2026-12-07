using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace AutoTrad.Core.Translation;

/// <summary>
/// Traduction via l'API DeepL (offre gratuite : 500 000 caractères/mois).
/// Les clés gratuites se terminent par ":fx" et utilisent api-free.deepl.com.
/// </summary>
public sealed class DeepLTranslator : ITranslator
{
    private readonly HttpClient _http;

    public string Name => "DeepL";

    public DeepLTranslator(string apiKey, HttpClient? http = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) throw new ArgumentException("Clé DeepL manquante (DEEPL_API_KEY).");
        _http = http ?? new HttpClient();
        _http.BaseAddress ??= new Uri(apiKey.EndsWith(":fx") ? "https://api-free.deepl.com" : "https://api.deepl.com");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", apiKey);
    }

    public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, TranslationOptions options, CancellationToken ct = default) =>
        TranslateWithContextAsync(texts, texts, options, ct);

    /// <summary>Une seule bulle : le reste de la page est passé à DeepL comme contexte (non facturé).</summary>
    public async Task<string> TranslateOneAsync(IReadOnlyList<string> texts, IReadOnlyList<string> translations, int index,
                                                TranslationOptions options, CancellationToken ct = default) =>
        (await TranslateWithContextAsync([texts[index]], texts, options, ct))[0];

    private async Task<IReadOnlyList<string>> TranslateWithContextAsync(IReadOnlyList<string> texts, IReadOnlyList<string> context,
                                                                       TranslationOptions options, CancellationToken ct)
    {
        if (texts.Count == 0) return Array.Empty<string>();
        // DeepL traduit mieux en casse normale qu'en MAJUSCULES.
        var prepared = texts.Select(SentenceCase).ToList();
        var body = new Dictionary<string, object?>
        {
            ["text"] = prepared,
            ["source_lang"] = options.SourceLanguage.ToUpperInvariant(),
            ["target_lang"] = options.TargetLanguage.ToUpperInvariant(),
            ["formality"] = "prefer_less",
            ["context"] = string.Join("\n", context.Select(SentenceCase)),
        };
        using var resp = await _http.PostAsJsonAsync("/v2/translate", body, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var list = doc.RootElement.GetProperty("translations").EnumerateArray()
            .Select(t => t.GetProperty("text").GetString() ?? "").ToList();
        return ApplyGlossary(list, options);
    }

    public static string SentenceCase(string text)
    {
        var letters = text.Where(char.IsLetter).ToList();
        if (letters.Count == 0 || letters.Any(char.IsLower)) return text;
        var lower = text.ToLowerInvariant().ToCharArray();
        var capitalize = true;
        for (var i = 0; i < lower.Length; i++)
        {
            if (capitalize && char.IsLetter(lower[i])) { lower[i] = char.ToUpperInvariant(lower[i]); capitalize = false; }
            if (lower[i] is '.' or '!' or '?') capitalize = true;
            // "I" anglais isolé.
            if (lower[i] == 'i' && (i == 0 || !char.IsLetter(lower[i - 1])) && (i + 1 == lower.Length || !char.IsLetter(lower[i + 1])))
                lower[i] = 'I';
        }
        return new string(lower);
    }

    private static IReadOnlyList<string> ApplyGlossary(List<string> list, TranslationOptions o)
    {
        if (o.Glossary.Count == 0) return list;
        return list.Select(t => o.Glossary.Aggregate(t, (acc, kv) => acc.Replace(kv.Key, kv.Value, StringComparison.OrdinalIgnoreCase))).ToList();
    }
}
