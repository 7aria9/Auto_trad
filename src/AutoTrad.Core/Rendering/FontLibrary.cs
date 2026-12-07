using System.Text.RegularExpressions;
using SkiaSharp;

namespace AutoTrad.Core.Rendering;

/// <summary>Police prête à dessiner : si la variante n'existe pas, le gras ou l'italique sont simulés.</summary>
public sealed record FontFace(SKTypeface Typeface, bool FakeBold, float SkewX, string Description)
{
    public SKPaint CreatePaint(float size) => new()
    {
        Typeface = Typeface, TextSize = size, IsAntialias = true, FakeBoldText = FakeBold, TextSkewX = SkewX,
    };
}

/// <summary>
/// Trouve la police de chaque variante (normal, gras, italique, gras italique) d'une famille, par exemple
/// « Komika Text » : d'abord dans les dossiers de polices de l'appli, puis parmi les polices installées,
/// puis dans les familles de secours.
/// </summary>
public sealed class FontLibrary : IDisposable
{
    private sealed record Candidate(SKTypeface Typeface, string Family, string Name, bool Bold, bool Italic, string Source);

    private readonly List<Candidate> _candidates = new();
    private readonly List<SKTypeface> _owned = new();
    private readonly Dictionary<FontVariant, FontFace> _cache = new();
    private readonly IReadOnlyList<string> _families;

    public FontLibrary(TextStyle style, IEnumerable<string>? folders = null)
    {
        var searchFolders = (folders ?? [Path.Combine(AppContext.BaseDirectory, "fonts")]).ToList();
        if (style.FontPath is { Length: > 0 } path && File.Exists(path))
        {
            // Fichier choisi à la main : sa famille passe en premier, ses variantes sont cherchées à côté de lui.
            if (Load(path, "fichier choisi") is { } chosen)
            {
                _families = new[] { chosen.Family }.Concat(Families(style)).ToList();
                searchFolders.Insert(0, Path.GetDirectoryName(path)!);
            }
        }
        _families ??= Families(style).ToList();

        foreach (var folder in searchFolders.Where(Directory.Exists).Distinct())
        foreach (var file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)))
            Load(file, "dossier " + folder);

        AddInstalled();
    }

    /// <summary>Dossiers où déposer les polices : « fonts » à côté de l'exe et dans les réglages de l'utilisateur.</summary>
    public static IReadOnlyList<string> DefaultFolders(string baseDirectory, string userDirectory) =>
        [Path.Combine(baseDirectory, "fonts"), Path.Combine(userDirectory, "fonts")];

    /// <summary>La famille demandée (et non une famille de secours) a-t-elle été trouvée ?</summary>
    public bool HasPrimaryFamily => _candidates.Any(c => Matches(c, _families[0]));

    public FontFace Get(FontVariant variant)
    {
        if (variant == FontVariant.Auto) variant = FontVariant.Regular;
        lock (_cache)
        {
            if (_cache.TryGetValue(variant, out var face)) return face;
            face = Resolve(variant);
            _cache[variant] = face;
            return face;
        }
    }

    /// <summary>Résumé lisible : quelle police est utilisée pour chaque variante.</summary>
    public string Describe() => string.Join(" · ",
        new[] { FontVariant.Regular, FontVariant.Bold, FontVariant.Italic, FontVariant.BoldItalic }
            .Select(v => $"{v.Label()} : {Get(v).Description}"));

    private FontFace Resolve(FontVariant variant)
    {
        bool bold = variant.IsBold(), italic = variant.IsItalic();
        foreach (var family in _families)
        {
            var best = _candidates
                .Where(c => Matches(c, family))
                .Select(c => (c, score: (c.Bold != bold ? 10 : 0) + (c.Italic != italic ? 10 : 0) + ExtraWords(c, family)
                                         + (c.Bold && !bold ? 5 : 0))) // un gras pour du normal est pire qu'un normal pour du gras
                .OrderBy(x => x.score)
                .Select(x => x.c)
                .FirstOrDefault();
            if (best is null) continue;
            var fakeBold = bold && !best.Bold;
            var fakeItalic = italic && !best.Italic;
            var description = best.Name + (fakeBold ? " (gras simulé)" : "") + (fakeItalic ? " (italique simulé)" : "");
            return new FontFace(best.Typeface, fakeBold, fakeItalic ? -0.2f : 0, description);
        }
        return new FontFace(SKTypeface.Default, bold, italic ? -0.2f : 0, "police par défaut");
    }

    private static IEnumerable<string> Families(TextStyle style) =>
        new[] { style.FontFamily }.Concat(style.FallbackFamilies ?? []).Where(f => !string.IsNullOrWhiteSpace(f));

    private Candidate? Load(string file, string source)
    {
        SKTypeface? tf;
        try { tf = SKTypeface.FromFile(file); }
        catch { return null; }
        if (tf is null) return null;
        _owned.Add(tf);
        var stem = Path.GetFileNameWithoutExtension(file);
        var c = Describe(tf, tf.FamilyName + " " + stem, source);
        _candidates.Add(c);
        return c;
    }

    private void AddInstalled()
    {
        var manager = SKFontManager.Default;
        var installed = manager.GetFontFamilies();
        foreach (var family in _families)
        foreach (var name in installed.Where(n => Compact(n).StartsWith(Compact(family), StringComparison.Ordinal)))
        foreach (var fs in new[] { SKFontStyle.Normal, SKFontStyle.Bold, SKFontStyle.Italic, SKFontStyle.BoldItalic })
        {
            var tf = manager.MatchFamily(name, fs);
            if (tf is null) continue;
            if (_candidates.Any(c => c.Source == "installée" && c.Typeface.FamilyName == tf.FamilyName
                                     && c.Typeface.FontWeight == tf.FontWeight && c.Typeface.FontSlant == tf.FontSlant))
            {
                tf.Dispose();
                continue;
            }
            _owned.Add(tf);
            _candidates.Add(Describe(tf, name + " " + StyleName(tf), "installée"));
        }
    }

    private static Candidate Describe(SKTypeface tf, string fullName, string source)
    {
        var lower = fullName.ToLowerInvariant();
        var bold = tf.FontWeight >= 600 || Regex.IsMatch(lower, "bold|heavy|black");
        var italic = tf.FontSlant != SKFontStyleSlant.Upright || Regex.IsMatch(lower, "italic|oblique");
        var name = tf.FamilyName + (bold || italic ? " " + VariantName(bold, italic) : "");
        return new Candidate(tf, tf.FamilyName, name, bold, italic, source);
    }

    private static string StyleName(SKTypeface tf) =>
        VariantName(tf.FontWeight >= 600, tf.FontSlant != SKFontStyleSlant.Upright);

    private static string VariantName(bool bold, bool italic) => (bold, italic) switch
    {
        (true, true) => "Bold Italic", (true, false) => "Bold", (false, true) => "Italic", _ => "Regular",
    };

    private static bool Matches(Candidate c, string family)
    {
        var f = Compact(family);
        return Compact(c.Family).StartsWith(f, StringComparison.Ordinal);
    }

    /// <summary>Mots en plus du nom de famille (« Kaps », « Tight »…) : variante moins standard, légère pénalité.</summary>
    private static int ExtraWords(Candidate c, string family)
    {
        var rest = Compact(c.Family);
        var f = Compact(family);
        rest = rest.StartsWith(f, StringComparison.Ordinal) ? rest[f.Length..] : rest;
        rest = Regex.Replace(rest, "regular|normal|book|roman|plain|bold|italic|oblique", "");
        return rest.Length > 0 ? 1 : 0;
    }

    private static string Compact(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]", "");

    public void Dispose()
    {
        foreach (var tf in _owned) tf.Dispose();
    }
}
