using Anthropic;
using Anthropic.Models.Beta.Messages;

namespace AutoTrad.Core.Translation;

/// <summary>
/// Traduction par l'API Claude (Anthropic). Clé lue dans ANTHROPIC_API_KEY
/// (ou identifiants de <c>ant auth login</c>). Meilleure qualité pour les dialogues et l'argot.
/// </summary>
public sealed class ClaudeTranslator : ITranslator
{
    private readonly AnthropicClient _client;
    private readonly string _model;
    private readonly Effort _effort;

    public string Name => $"Claude ({_model})";

    public ClaudeTranslator(string? apiKey = null, string model = "claude-opus-5-5", string effort = "medium")
    {
        _client = string.IsNullOrWhiteSpace(apiKey) ? new AnthropicClient() : new AnthropicClient { ApiKey = apiKey };
        _model = model;
        _effort = effort.ToLowerInvariant() switch
        {
            "low" => Effort.Low,
            "high" => Effort.High,
            _ => Effort.Medium,
        };
    }

    public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, TranslationOptions options, CancellationToken ct = default)
    {
        if (texts.Count == 0) return Array.Empty<string>();

        var response = await _client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = _model,
            MaxTokens = 16000,
            System = LlmPrompt.System(options),
            OutputConfig = new BetaOutputConfig { Effort = _effort },
            // Si une requête est refusée par les filtres de sécurité, l'API la relance sur un modèle de repli.
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            Messages = [new BetaUserMessageParam { Content = LlmPrompt.User(texts) }],
        }, ct);

        if (response.StopReason == "refusal")
            throw new InvalidOperationException("Claude a refusé de traduire cette page.");

        var text = string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        return LlmPrompt.ParseTranslations(text, texts.Count);
    }
}
