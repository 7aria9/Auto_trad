namespace AutoTrad.Core.Translation;

public sealed class TranslationOptions
{
    /// <summary>Code langue source (ISO 639-1), ex. "EN".</summary>
    public string SourceLanguage { get; set; } = "EN";
    /// <summary>Code langue cible (ISO 639-1), ex. "FR".</summary>
    public string TargetLanguage { get; set; } = "FR";
    /// <summary>Glossaire imposé : noms de personnages, techniques, lieux… (source → traduction).</summary>
    public Dictionary<string, string> Glossary { get; set; } = new();
    /// <summary>Contexte libre (titre de la série, ton, tutoiement/vouvoiement…) passé aux moteurs LLM.</summary>
    public string? Context { get; set; }

    /// <summary>Lit un glossaire saisi à la main : une entrée par ligne, « terme = traduction ».</summary>
    public static Dictionary<string, string> ParseGlossary(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim().Length > 0 && parts[1].Trim().Length > 0)
                result[parts[0].Trim()] = parts[1].Trim();
        }
        return result;
    }
}

public interface ITranslator
{
    string Name { get; }

    /// <summary>
    /// Traduit toutes les bulles d'une page en un seul appel, dans l'ordre de lecture,
    /// pour que le moteur garde le contexte du dialogue. Retourne autant de lignes qu'en entrée.
    /// </summary>
    Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, TranslationOptions options, CancellationToken ct = default);

    /// <summary>
    /// Traduit une seule bulle de la page (<paramref name="index"/>), les autres servant de contexte :
    /// <paramref name="texts"/> = textes d'origine de la page dans l'ordre de lecture,
    /// <paramref name="translations"/> = traductions actuelles (vides si absentes), pour rester cohérent avec elles.
    /// Par défaut, le moteur ne reçoit que la bulle elle-même.
    /// </summary>
    async Task<string> TranslateOneAsync(IReadOnlyList<string> texts, IReadOnlyList<string> translations, int index,
                                         TranslationOptions options, CancellationToken ct = default) =>
        (await TranslateAsync([texts[index]], options, ct))[0];
}

/// <summary>Ne traduit rien : utile pour tester le pipeline ou saisir les traductions à la main.</summary>
public sealed class ManualTranslator : ITranslator
{
    public string Name => "Manuel";
    public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, TranslationOptions options, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>(texts.Select(_ => "").ToList());
}

/// <summary>Moteur non configuré (clé manquante…) : l'erreur est levée seulement quand on traduit.</summary>
public sealed class UnavailableTranslator(string reason) : ITranslator
{
    public string Name => "Non configuré";
    public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, TranslationOptions options, CancellationToken ct = default) =>
        throw new InvalidOperationException(reason);
}
