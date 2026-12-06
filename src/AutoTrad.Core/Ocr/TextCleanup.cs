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
        return text;
    }

    [GeneratedRegex(@"(\w)-\s*\n\s*(?=\w)")] private static partial Regex HyphenBreak();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
