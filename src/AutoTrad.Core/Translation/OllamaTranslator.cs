using System.Net.Http.Json;
using System.Text.Json;

namespace AutoTrad.Core.Translation;

/// <summary>
/// Traduction 100 % locale via Ollama (https://ollama.com), ex. modèle "qwen2.5:14b" ou "mistral-nemo".
/// Gratuit et hors ligne, qualité selon le modèle et le GPU.
/// </summary>
public sealed class OllamaTranslator : ITranslator
{
    private readonly HttpClient _http;
    private readonly string _model;

    public string Name => $"Ollama ({_model})";

    public OllamaTranslator(string model = "qwen2.5:14b", string endpoint = "http://localhost:11434", HttpClient? http = null)
    {
        _model = model;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _http.BaseAddress ??= new Uri(endpoint);
    }

    public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, TranslationOptions options, CancellationToken ct = default)
    {
        if (texts.Count == 0) return Array.Empty<string>();
        return LlmPrompt.ParseTranslations(await AskAsync(LlmPrompt.System(options), LlmPrompt.User(texts), ct), texts.Count);
    }

    public async Task<string> TranslateOneAsync(IReadOnlyList<string> texts, IReadOnlyList<string> translations, int index,
                                                TranslationOptions options, CancellationToken ct = default) =>
        LlmPrompt.ParseTranslations(await AskAsync(LlmPrompt.SystemOne(options), LlmPrompt.UserOne(texts, translations, index), ct), 1)[0];

    private async Task<string> AskAsync(string system, string user, CancellationToken ct)
    {
        var body = new
        {
            model = _model,
            stream = false,
            format = "json",
            messages = new[]
            {
                new { role = "system", content = system },
                new { role = "user", content = user },
            },
        };
        using var resp = await _http.PostAsJsonAsync("/api/chat", body, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        return doc.RootElement.GetProperty("message").GetProperty("content").GetString() ?? "";
    }
}
