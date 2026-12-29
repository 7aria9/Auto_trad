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
    /// <summary>Famille choisie telle quelle dans la liste : « Arial » ne doit pas donner « Arial Black ».</summary>
    private readonly string? _exact;

    /// <param name="exactFamily"><see cref="TextStyle.FontFamily"/> est un nom de famille exact, pas le début d'un nom.</param>
    public FontLibrary(TextStyle style, IEnumerable<string>? folders = null, bool exactFamily = false)
    {
        if (exactFamily) _exact = style.FontFamily;
        var searchFolders = (folders ?? [Path.Combine(AppContext.BaseDirectory, "fonts")]).ToList();
        if (style.FontPath is { Length: > 0 } path && File.Exists(path))
        {
            // Fichier choisi à la main : sa famille passe en premier, ses variantes sont cherchées à côté de lui.
            if (Load(path, "fichier choisi") is { } chosen)
            {
                FileFamily = chosen.Family;
                _families = new[] { chosen.Family }.Concat(Families(style)).ToList();
                searchFolders.Insert(0, Path.GetDirectoryName(path)!);
            }
        }
        _families ??= Families(style).ToList();

        foreach (var folder in searchFolders.Where(Directory.Exists).Distinct())
        foreach (var file in FontFiles(folder))
            Load(file, "dossier " + folder);

        AddInstalled();
    }

    /// <summary>Dossiers où déposer les polices : « fonts » à côté de l'exe et dans les réglages de l'utilisateur.</summary>
    public static IReadOnlyList<string> DefaultFolders(string baseDirectory, string userDirectory) =>
        [Path.Combine(baseDirectory, "fonts"), Path.Combine(userDirectory, "fonts")];

    /// <summary>Famille du fichier choisi à la main (<see cref="TextStyle.FontPath"/>), ou null.</summary>
    public string? FileFamily { get; }

    /// <summary>
    /// Familles que l'on peut choisir : d'abord celles des fichiers déposés dans les dossiers de polices
    /// (et du fichier choisi à la main), puis celles installées sur l'ordinateur, par ordre alphabétique.
    /// </summary>
    public static IReadOnlyList<string> AvailableFamilies(IEnumerable<string> folders, string? fontPath = null)
    {
        var files = folders.Where(Directory.Exists).SelectMany(FontFiles).ToList();
        if (fontPath is { Length: > 0 } && File.Exists(fontPath)) files.Add(fontPath);
        var own = new List<string>();
        foreach (var file in files)
        {
            try
            {
                using var tf = SKTypeface.FromFile(file);
                if (tf is not null) own.Add(tf.FamilyName);
            }
            catch { /* fichier illisible : ignoré, comme au chargement */ }
        }
        return Sorted(own).Concat(Sorted(SKFontManager.Default.GetFontFamilies()))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        static IEnumerable<string> Sorted(IEnumerable<string> names) => names
            .Where(n => !string.IsNullOrWhiteSpace(n) && n[0] is not ('@' or '.')) // variantes verticales et polices système cachées
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase);
    }

    private static IEnumerable<string> FontFiles(string folder) =>
        Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".otf", StringComparison.OrdinalIgnoreCase));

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
                .Select(c => (c, score: (c.Bold != bold ? 10 : 0) + (c.Italic != italic ? 10 : 0) + ExtraWords(c.Family, family)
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
        foreach (var name in installed.Where(n => Matches(n, family)))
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
            // Nom exact demandé : on garde ce nom (le système peut en rendre un autre, traduit par exemple).
            var described = Describe(tf, name + " " + StyleName(tf), "installée");
            _candidates.Add(family == _exact ? described with { Family = name } : described);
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

    private bool Matches(Candidate c, string family) => Matches(c.Family, family);

    private bool Matches(string name, string family)
    {
        if (name.Equals(family, StringComparison.OrdinalIgnoreCase)) return true;
        var f = Compact(family);
        // Nom sans lettre latine (« メイリオ ») : seul le nom exact convient, sinon tout correspondrait.
        if (f.Length == 0 || !Compact(name).StartsWith(f, StringComparison.Ordinal)) return false;
        // Nom exact : seules ses variantes rangées à part (« Komika Text Bold ») sont acceptées.
        return family != _exact || ExtraWords(name, family) == 0;
    }

    /// <summary>Mots en plus du nom de famille (« Kaps », « Tight »…) : variante moins standard, légère pénalité.</summary>
    private static int ExtraWords(string name, string family)
    {
        var rest = Compact(name);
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
