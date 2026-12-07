using System.Text.RegularExpressions;

namespace AutoTrad.Core.Ocr;

public static partial class TextCleanup
{
    /// <summary>
    /// Nettoie la sortie OCR : recolle les mots coupés par un tiret en fin de ligne,
    /// fusionne les lignes (une bulle = une phrase) et normalise les espaces.
    /// </summary>
    public static string Normalize(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = raw.Replace('\r', '\n').Replace('|', 'I');
        text = HyphenBreak().Replace(text, "$1");
        text = text.Replace('\n', ' ');
        text = Spaces().Replace(text, " ").Trim();
        text = text.Replace(" ,", ",").Replace(" .", ".").Replace(" !", "!").Replace(" ?", "?");
        text = StraySymbols().Replace(text, " ");
        text = Spaces().Replace(text, " ").Trim();
        return text;
    }

    /// <summary>Retire les guillemets ou apostrophes isolés en début et fin (bruit fréquent sur les titres).</summary>
    public static string TrimQuotes(string text)
    {
        var t = text.Trim();
        var quotes = "'‘’\"“”`.,";
        while (t.Length > 0 && quotes.Contains(t[0])) t = t[1..].TrimStart();
        while (t.Length > 0 && "'‘’\"“”`,".Contains(t[^1])) t = t[..^1].TrimEnd();
        return t;
    }

    /// <summary>
    /// Décide si un mot lu par l'OCR est gardé : bonne confiance, ou mot composé surtout de lettres.
    /// Les symboles isolés (/, \, ~, —, «  ») viennent presque toujours du contour ou du dessin.
    /// </summary>
    public static bool KeepWord(string word, float confidence, float minConfidence)
    {
        var letters = word.Count(char.IsLetterOrDigit);
        if (letters == 0) return IsPunctuation().IsMatch(word) && confidence >= minConfidence;
        var ratio = letters / (double)word.Length;
        if (confidence >= minConfidence) return ratio >= 0.5 || letters >= 2;
        // Confiance moyenne : seulement les vrais mots (au moins 2 lettres, peu de symboles).
        return confidence >= minConfidence * 0.6 && letters >= 2 && ratio >= 0.6;
    }

    [GeneratedRegex(@"^[.!?…,'""-]+$")] private static partial Regex IsPunctuation();

    [GeneratedRegex(@"(\w)-\s*\n\s*(?=\w)")] private static partial Regex HyphenBreak();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    /// <summary>Symboles isolés entre espaces ou en bord de texte.</summary>
    [GeneratedRegex(@"(?<=^|\s)[/\\|~_^=+*<>()\[\]{}—–]+(?=\s|$)")] private static partial Regex StraySymbols();
}
