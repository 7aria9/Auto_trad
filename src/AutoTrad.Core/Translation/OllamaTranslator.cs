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
        var body = new
        {
            model = _model,
            stream = false,
            format = "json",
            messages = new[]
            {
                new { role = "system", content = LlmPrompt.System(options) },
                new { role = "user", content = LlmPrompt.User(texts) },
            },
        };
        using var resp = await _http.PostAsJsonAsync("/api/chat", body, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var content = doc.RootElement.GetProperty("message").GetProperty("content").GetString() ?? "";
        return LlmPrompt.ParseTranslations(content, texts.Count);
    }
}
