using AutoTrad.Core.Analysis;
using AutoTrad.Core.Models;
using SkiaSharp;

namespace AutoTrad.Core.Rendering;

public sealed class TextStyle
{
    /// <summary>Chemin d'un fichier .ttf/.otf choisi à la main : sa famille passe avant <see cref="FontFamily"/>.</summary>
    public string? FontPath { get; set; }
    /// <summary>Famille de police (dossier « fonts » ou polices installées). Les variantes gras/italique sont prises dans cette famille.</summary>
    public string FontFamily { get; set; } = DefaultFamily;
    /// <summary>Familles essayées si <see cref="FontFamily"/> est introuvable.</summary>
    public List<string> FallbackFamilies { get; set; } = ["Komika Hand", "Komika Axis", "Comic Neue", "Comic Sans MS"];

    public const string DefaultFamily = "Komika Text";

    /// <summary>Famille pour les textes libres (titres, noms de techniques), plus grasse et plus « affiche ».</summary>
    public string TitleFontFamily { get; set; } = "Komika Title";
    public List<string> TitleFallbackFamilies { get; set; } = ["Komika Axis", "Komika Display", "Komika Text", "Comic Neue", "Comic Sans MS"];
    /// <summary>Police des textes libres dont la police est « Auto » : celle des titres ou celle des bulles.</summary>
    public TextFont FreeTextFont { get; set; } = TextFont.Title;
    public bool UpperCase { get; set; } = true;
    public float MinFontSize { get; set; } = 10;
    public float MaxFontSize { get; set; } = 42;
    public float LineSpacing { get; set; } = 1.1f;
    /// <summary>Marge intérieure (fraction) quand la forme de la bulle est inconnue : on écrit alors dans l'ellipse inscrite.</summary>
    public float PaddingX { get; set; } = 0.08f;
    public float PaddingY { get; set; } = 0.10f;
    public string Color { get; set; } = "#000000";
    /// <summary>Contour blanc autour des lettres (0 = aucun), utile sur un fond mal effacé.</summary>
    public float StrokeWidth { get; set; } = 0;
    /// <summary>Taille maximale relative au texte d'origine (1.2 = 20 % plus grand au plus).</summary>
    public float MaxScaleVsOriginal { get; set; } = 1.2f;
}

public sealed record TextLine(string Text, float X, float Baseline, float Width);
public sealed record TextLayout(float FontSize, IReadOnlyList<TextLine> Lines, float LineHeight)
{
    public bool Overflows { get; init; }
}

/// <summary>
/// Écrit le texte traduit dans la bulle : les lignes suivent la forme réelle de la bulle (plus courtes en
/// haut et en bas d'un ovale), la taille est la plus grande qui tient, plafonnée par la taille du texte d'origine.
/// </summary>
public sealed class TextRenderer : IDisposable
{
    private readonly TextStyle _style;
    private readonly FontLibrary _fonts;
    private readonly FontLibrary _titleFonts;
    private readonly List<string>? _fontFolders;
    /// <summary>Polices choisies bulle par bulle, chargées à la première utilisation.</summary>
    private readonly Dictionary<string, FontLibrary> _chosenFonts = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="fontFolders">Dossiers où chercher les fichiers de police (en plus des polices installées).</param>
    public TextRenderer(TextStyle? style = null, IEnumerable<string>? fontFolders = null)
    {
        _style = style ?? new TextStyle();
        var folders = _fontFolders = fontFolders?.ToList();
        _fonts = new FontLibrary(_style, folders);
        _titleFonts = new FontLibrary(TitleStyle(_style), folders);
    }

    /// <summary>Style de recherche de la police des titres (textes libres).</summary>
    public static TextStyle TitleStyle(TextStyle style) => new()
    {
        FontPath = null,
        FontFamily = string.IsNullOrWhiteSpace(style.TitleFontFamily) ? style.FontFamily : style.TitleFontFamily,
        FallbackFamilies = (style.TitleFallbackFamilies ?? []).ToList(),
    };

    public FontLibrary Fonts => _fonts;
    public FontLibrary TitleFonts => _titleFonts;

    /// <summary>
    /// Polices à utiliser : celle choisie pour la bulle, sinon police des bulles pour une bulle et police
    /// réglée dans les Options (celle des titres par défaut) pour un texte libre.
    /// </summary>
    public FontLibrary FontsFor(bool freeText, TextFont font = TextFont.Auto)
    {
        if (font == TextFont.Auto) font = freeText ? _style.FreeTextFont : TextFont.Bubble;
        return font == TextFont.Title ? _titleFonts : _fonts;
    }

    /// <summary>
    /// Polices de la famille choisie pour une bulle. Introuvable (projet ouvert sur un autre ordinateur, police
    /// supprimée) : les polices habituelles de la bulle, celles de <see cref="FontsFor(bool, TextFont)"/>.
    /// </summary>
    public FontLibrary FontsFor(bool freeText, TextFont font, string? family)
    {
        var usual = FontsFor(freeText, font);
        if (string.IsNullOrWhiteSpace(family)) return usual;
        if (family.Equals(_fonts.FileFamily, StringComparison.OrdinalIgnoreCase)) return _fonts;
        lock (_chosenFonts)
        {
            if (!_chosenFonts.TryGetValue(family, out var chosen))
                _chosenFonts[family] = chosen = new FontLibrary(
                    new TextStyle { FontFamily = family, FallbackFamilies = [] }, _fontFolders, exactFamily: true);
            return chosen.HasPrimaryFamily ? chosen : usual;
        }
    }

    /// <param name="font">Police : Auto (bulles pour une bulle, réglage des Options pour un texte libre), bulles ou titres.</param>
    /// <param name="outline">Contour : Auto (Options pour une bulle, original pour un texte libre), blanc ou aucun.</param>
    /// <param name="vertical">Position verticale du texte dans le cadre.</param>
    /// <param name="horizontal">Position horizontale du texte dans le cadre.</param>
    /// <param name="family">Famille choisie pour la bulle ; passe avant <paramref name="font"/>.</param>
    /// <param name="fontSize">Taille imposée (pixels) ; null = la plus grande qui tient.</param>
    /// <returns>Taille de police utilisée (0 si rien n'est écrit).</returns>
    public float Draw(SKCanvas canvas, Box bubble, string text, BubbleShape? shape = null, FontVariant variant = FontVariant.Regular,
        string? sourceText = null, TextOutline outline = TextOutline.Auto, TextFont font = TextFont.Auto,
        TextVertical vertical = TextVertical.Middle, TextHorizontal horizontal = TextHorizontal.Center,
        string? family = null, double? fontSize = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        if (shape?.Effect is { } effect)
        {
            var freeLayout = Layout(text, bubble, shape, variant, sourceText, font, vertical, horizontal, family, fontSize);
            var ratio = shape.LetterHeight > 0 ? (float)(freeLayout.FontSize * 0.72 / shape.LetterHeight) : 1f;
            DrawWithEffect(canvas, freeLayout, FontsFor(true, font, family).Get(variant), effect, Math.Clamp(ratio, 0.4f, fontSize is null ? 1.5f : 4f), outline);
            return freeLayout.FontSize;
        }
        var face = FontsFor(shape?.IsFreeText == true, font, family).Get(variant);
        var layout = Layout(text, bubble, shape, variant, sourceText, font, vertical, horizontal, family, fontSize);
        var strokeWidth = BubbleStrokeWidth(outline, layout.FontSize);

        using var fill = face.CreatePaint(layout.FontSize);
        fill.Color = SKColor.Parse(_style.Color);
        fill.Style = SKPaintStyle.Fill;
        using var stroke = face.CreatePaint(layout.FontSize);
        stroke.Color = SKColors.White;
        stroke.Style = SKPaintStyle.Stroke;
        stroke.StrokeWidth = strokeWidth;
        stroke.StrokeJoin = SKStrokeJoin.Round;
        foreach (var line in layout.Lines)
        {
            if (strokeWidth > 0) canvas.DrawText(line.Text, line.X, line.Baseline, stroke);
            canvas.DrawText(line.Text, line.X, line.Baseline, fill);
        }
        return layout.FontSize;
    }

    /// <summary>
    /// Épaisseur du contour blanc d'une bulle : celle des Options en Auto ; « blanc » forcé avec un contour
    /// réglé à 0 dans les Options prend une épaisseur proportionnelle à la taille du texte.
    /// </summary>
    public float BubbleStrokeWidth(TextOutline outline, float fontSize) => outline switch
    {
        TextOutline.None => 0,
        TextOutline.White => _style.StrokeWidth > 0 ? _style.StrokeWidth : AutoStrokeWidth(fontSize),
        _ => _style.StrokeWidth,
    };

    /// <summary>Contour blanc par défaut : environ 1/6 de la taille de police (min. 2 px).</summary>
    public static float AutoStrokeWidth(float fontSize) => Math.Max(2f, fontSize / 6f);

    /// <summary>Calcule la mise en page : taille de police et position de chaque ligne.</summary>
    public TextLayout Layout(string text, Box bubble, BubbleShape? shape = null, FontVariant variant = FontVariant.Regular,
        string? sourceText = null, TextFont font = TextFont.Auto,
        TextVertical vertical = TextVertical.Middle, TextHorizontal horizontal = TextHorizontal.Center,
        string? family = null, double? fontSize = null)
    {
        var free = shape?.IsFreeText == true;
        var face = FontsFor(free, font, family).Get(variant);
        // Bulles : majuscules (style BD). Texte libre : même casse que l'original (« Heaven's Path » reste en casse titre).
        var upper = free
            ? sourceText is { Length: > 0 } src && src.Any(char.IsLetter) && !src.Any(char.IsLower)
            : _style.UpperCase;
        if (upper) text = text.ToUpperInvariant();
        text = KeepFrenchPunctuation(text);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // Zone où l'on peut écrire : l'intérieur de la bulle, ou l'ellipse inscrite si la forme est inconnue.
        var inFrame = new Zone(bubble.Y + bubble.Height * _style.PaddingY, bubble.Bottom - bubble.Height * _style.PaddingY,
            bubble.Y + bubble.Height / 2f, (y0, y1) => EllipseSpan(bubble, y0, y1));
        var zone = inFrame;
        if (shape is not null)
        {
            var (top, bottom, centerY) = shape.VerticalExtent();
            zone = new Zone(top, bottom, centerY, shape.HorizontalSpan);
        }

        // Texte libre : pas de plafond fixe, seule la taille d'origine compte (un titre peut être très grand).
        var maxSize = free ? Math.Max(_style.MaxFontSize, bubble.Height) : _style.MaxFontSize;
        if (shape is { LetterHeight: > 0 })
            maxSize = Math.Min(maxSize, (float)(shape.LetterHeight / 0.72 * _style.MaxScaleVsOriginal)); // hauteur des capitales ≈ 0,72 × taille
        var minSize = _style.MinFontSize;
        maxSize = Math.Max(maxSize, minSize);
        // Taille choisie pour la bulle : respectée telle quelle, même hors des limites des Options.
        if (fontSize is > 0) minSize = maxSize = (float)Math.Clamp(fontSize.Value, 1, 1000);

        if (Place(zone) is { } result) return result;

        // La forme mesurée ne laisse pas la place d'écrire (intérieur mal estimé : contour hérissé, dessin…) :
        // repli sur l'ellipse inscrite dans le cadre plutôt que du texte minuscule au bord de la bulle.
        if (shape is not null && !free && Place(inFrame) is { } fallback) return fallback;
        return ForcedLayout(face, words, minSize, fontSize is > 0, bubble, vertical, horizontal);

        TextLayout? Place(Zone z) => FitCentered(face, words, minSize, maxSize, bubble, z, horizontal) is { } centered
            ? MoveVertically(face, words, centered, bubble, z, vertical, horizontal)
            : null;
    }

    /// <summary>Zone où l'on peut écrire : haut, bas, centre et largeur disponible entre deux hauteurs.</summary>
    private sealed record Zone(float Top, float Bottom, float CenterY, Func<float, float, (float L, float R)?> Span);

    /// <summary>
    /// Met le texte au milieu du cadre. Si ce milieu est mal placé dans la bulle (cadre décalé), le texte y serait
    /// nettement plus petit : on se rapproche alors du centre de la bulle, juste assez pour garder une taille normale.
    /// </summary>
    private TextLayout? FitCentered(FontFace face, string[] words, float minSize, float maxSize, Box frame, Zone zone, TextHorizontal horizontal)
    {
        var frameCenter = frame.Y + frame.Height / 2f;
        var inFrame = FitLayout(face, words, minSize, maxSize, frameCenter, frame, zone, horizontal);
        if (Math.Abs(frameCenter - zone.CenterY) < 1 || inFrame?.FontSize >= maxSize) return inFrame;
        var inZone = FitLayout(face, words, minSize, maxSize, zone.CenterY, frame, zone, horizontal);
        if (inZone is null) return inFrame;

        var enough = inZone.FontSize * 0.9f;
        if (inFrame?.FontSize >= enough) return inFrame;
        for (var t = 0.25f; t < 1; t += 0.25f)
        {
            var center = frameCenter + (zone.CenterY - frameCenter) * t;
            if (FitLayout(face, words, minSize, maxSize, center, frame, zone, horizontal) is { } between && between.FontSize >= enough)
                return between;
        }
        return inZone;
    }

    /// <summary>
    /// Haut ou bas : même taille et même nombre de lignes qu'au milieu, le bloc est glissé le plus près possible du
    /// bord du cadre où il tient encore (le haut et le bas d'un ovale sont trop étroits pour la première ligne).
    /// </summary>
    private TextLayout MoveVertically(FontFace face, string[] words, TextLayout centered, Box frame, Zone zone,
        TextVertical vertical, TextHorizontal horizontal)
    {
        if (vertical == TextVertical.Middle) return centered;
        using var paint = face.CreatePaint(centered.FontSize);
        var n = centered.Lines.Count;
        var height = n * centered.LineHeight;
        var from = centered.Lines[0].Baseline - BaselineOffset(paint, centered.LineHeight);
        var target = vertical == TextVertical.Top ? Math.Max(frame.Y, zone.Top) : Math.Min(frame.Bottom, zone.Bottom) - height;
        target = Math.Clamp(target, Math.Min(zone.Top, from), Math.Max(zone.Bottom - height, from));
        var steps = (int)Math.Ceiling(Math.Abs(from - target) / Math.Max(1, centered.FontSize / 8));
        for (var i = 0; i < steps; i++)
        {
            var blockTop = target + (from - target) * i / steps;
            if (PlaceBalanced(words, paint, n, blockTop, centered.LineHeight, frame, zone, horizontal) is { } lines)
                return centered with { Lines = lines };
        }
        return centered;
    }

    /// <summary>Plus grande taille (entre <paramref name="minSize"/> et <paramref name="maxSize"/>) qui tient dans la zone, ou null.</summary>
    private TextLayout? FitLayout(FontFace face, string[] words, float minSize, float maxSize, float centerY, Box frame, Zone zone,
        TextHorizontal horizontal)
    {
        TextLayout? best = null;
        float lo = minSize, hi = maxSize;
        if (TryLayout(face, words, hi, centerY, frame, zone, horizontal) is { } atMax) return atMax;
        if (minSize >= maxSize) return null;
        while (hi - lo > 0.5f)
        {
            var size = (lo + hi) / 2;
            var layout = TryLayout(face, words, size, centerY, frame, zone, horizontal);
            if (layout is not null) { best = layout; lo = size; }
            else hi = size;
        }
        return best ?? TryLayout(face, words, minSize, centerY, frame, zone, horizontal);
    }

    /// <summary>
    /// Texte libre : halo flou, contour épais puis remplissage en dégradé vertical, aux couleurs mesurées
    /// sur le texte d'origine. <paramref name="mode"/> peut remplacer le contour par un contour blanc ou le retirer.
    /// </summary>
    private void DrawWithEffect(SKCanvas canvas, TextLayout layout, FontFace face, Analysis.TextEffect effect, float scale,
        TextOutline mode = TextOutline.Auto)
    {
        if (layout.Lines.Count == 0) return;
        // Épaisseurs mesurées sur l'original, mises à l'échelle de la nouvelle taille de police.
        var top = layout.Lines[0].Baseline - layout.FontSize * 0.75f;
        var bottom = layout.Lines[^1].Baseline + layout.FontSize * 0.05f;
        var outline = (float)effect.OutlineWidth * scale;
        var halo = (float)effect.ShadowWidth * scale;
        var outlineColor = ToSk(effect.OutlineColor);
        switch (mode)
        {
            case TextOutline.None:
                outline = 0; halo = 0;
                break;
            case TextOutline.White:
                // Contour blanc net à la place du contour d'origine (épaisseur d'origine si elle existe).
                outline = outline > 0 ? outline : AutoStrokeWidth(layout.FontSize) / 2;
                outlineColor = SKColors.White;
                halo = 0;
                break;
        }

        if (halo > 0)
        {
            using var shadow = face.CreatePaint(layout.FontSize);
            shadow.Style = SKPaintStyle.Stroke;
            shadow.StrokeJoin = SKStrokeJoin.Round;
            shadow.StrokeWidth = 2 * (outline + halo * 0.6f);
            shadow.Color = ToSk(effect.ShadowColor).WithAlpha(200);
            shadow.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(1, halo * 0.5f));
            foreach (var line in layout.Lines) canvas.DrawText(line.Text, line.X, line.Baseline, shadow);
        }
        if (outline > 0)
        {
            using var stroke = face.CreatePaint(layout.FontSize);
            stroke.Style = SKPaintStyle.Stroke;
            stroke.StrokeJoin = SKStrokeJoin.Round;
            stroke.StrokeWidth = 2 * outline;
            stroke.Color = outlineColor;
            foreach (var line in layout.Lines) canvas.DrawText(line.Text, line.X, line.Baseline, stroke);
        }
        using var fill = face.CreatePaint(layout.FontSize);
        fill.Style = SKPaintStyle.Fill;
        fill.Shader = SKShader.CreateLinearGradient(new SKPoint(0, top), new SKPoint(0, bottom),
            [ToSk(effect.TopColor), ToSk(effect.BottomColor)], SKShaderTileMode.Clamp);
        foreach (var line in layout.Lines) canvas.DrawText(line.Text, line.X, line.Baseline, fill);
    }

    private static SKColor ToSk(OpenCvSharp.Scalar bgr) =>
        new((byte)Math.Clamp(bgr.Val2, 0, 255), (byte)Math.Clamp(bgr.Val1, 0, 255), (byte)Math.Clamp(bgr.Val0, 0, 255));

    /// <summary>Essaie de placer les mots à cette taille, avec 1, 2, 3… lignes centrées sur <paramref name="centerY"/>.</summary>
    private TextLayout? TryLayout(FontFace face, string[] words, float size, float centerY, Box frame, Zone zone, TextHorizontal horizontal)
    {
        using var paint = face.CreatePaint(size);
        var lineHeight = size * _style.LineSpacing;
        var maxLines = (int)((zone.Bottom - zone.Top) / lineHeight);

        for (var n = 1; n <= Math.Max(1, maxLines); n++)
        {
            var blockTop = Math.Max(zone.Top, centerY - n * lineHeight / 2);
            if (blockTop + n * lineHeight > zone.Bottom + 1) blockTop = zone.Bottom - n * lineHeight;
            if (blockTop < zone.Top - 1) return null;
            if (PlaceBalanced(words, paint, n, blockTop, lineHeight, frame, zone, horizontal) is { } lines)
                return new TextLayout(size, lines, lineHeight);
        }
        return null;
    }

    /// <summary>
    /// Lignes équilibrées : on cherche la largeur utile la plus faible qui permet encore de tout placer,
    /// pour éviter une première ligne pleine et une dernière ligne d'un seul mot.
    /// </summary>
    private static List<TextLine>? PlaceBalanced(string[] words, SKPaint paint, int n, float blockTop, float lineHeight,
        Box frame, Zone zone, TextHorizontal horizontal)
    {
        for (var fill = 0.55f; fill <= 1.001f; fill += 0.05f)
            if (PlaceLines(words, paint, n, blockTop, lineHeight, fill, frame, zone, horizontal) is { } lines)
                return lines;
        return null;
    }

    private static List<TextLine>? PlaceLines(string[] words, SKPaint paint, int n, float blockTop, float lineHeight,
        float fill, Box frame, Zone zone, TextHorizontal horizontal)
    {
        var texts = new List<(string Text, float Width, float L, float R)>();
        var w = 0;
        for (var i = 0; i < n; i++)
        {
            var y0 = blockTop + i * lineHeight + paint.TextSize * 0.15f; // haut des capitales, sous l'ascendante
            var y1 = blockTop + (i + 1) * lineHeight;
            if (zone.Span(y0, y1) is not { } s) return null;
            var available = (s.R - s.L) * fill;
            var current = "";
            while (w < words.Length)
            {
                var candidate = current.Length == 0 ? words[w] : current + " " + words[w];
                if (paint.MeasureText(candidate) > available) break;
                current = candidate; w++;
            }
            if (current.Length == 0) return null;
            texts.Add((current, paint.MeasureText(current), s.L, s.R));
        }
        if (w != words.Length) return null;

        // Toutes les lignes partagent le même axe (milieu, bord gauche ou bord droit du cadre). S'il ne tient pas
        // dans la bulle, l'axe est décalé du minimum ; à défaut d'axe commun, chaque ligne suit le bord de la bulle.
        var before = BeforeAxis(horizontal);
        var axis = Axis(frame, horizontal);
        var min = texts.Max(t => t.L + t.Width * before);
        var max = texts.Min(t => t.R - t.Width * (1 - before));
        if (min <= max) axis = Math.Clamp(axis, min, max);
        var offset = BaselineOffset(paint, lineHeight);
        return texts.Select((t, i) => new TextLine(t.Text,
            Math.Clamp(axis - t.Width * before, t.L, Math.Max(t.L, t.R - t.Width)),
            blockTop + i * lineHeight + offset, t.Width)).ToList();
    }

    /// <summary>Abscisse sur laquelle les lignes sont alignées dans le cadre.</summary>
    private static float Axis(Box frame, TextHorizontal horizontal) => frame.X + frame.Width * BeforeAxis(horizontal);

    /// <summary>Part d'une ligne placée à gauche de l'axe : 0 = ligne calée à gauche, 1 = calée à droite.</summary>
    private static float BeforeAxis(TextHorizontal horizontal) => horizontal switch
    {
        TextHorizontal.Left => 0f,
        TextHorizontal.Right => 1f,
        _ => 0.5f,
    };

    /// <summary>
    /// Du haut de la ligne à sa ligne de base, pour que les capitales soient au milieu de la ligne quelle que soit
    /// la police (les métriques d'ascendante varient beaucoup et décalaient le texte vers le haut ou le bas).
    /// </summary>
    private static float BaselineOffset(SKPaint paint, float lineHeight)
    {
        var bounds = new SKRect();
        paint.MeasureText("H", ref bounds);
        var capHeight = bounds.Height > 0 ? bounds.Height : paint.TextSize * 0.72f;
        return (lineHeight + capHeight) / 2;
    }

    /// <summary>
    /// Dernier recours : le texte peut déborder. Taille minimale automatique : les mots trop longs sont coupés.
    /// Taille choisie à la main (<paramref name="chosen"/>) : toute la largeur du cadre sert et aucun mot n'est coupé.
    /// </summary>
    private TextLayout ForcedLayout(FontFace face, string[] words, float size, bool chosen, Box bubble,
        TextVertical vertical, TextHorizontal horizontal)
    {
        using var paint = face.CreatePaint(size);
        var maxWidth = chosen ? Math.Max(bubble.Width, words.Max(w => paint.MeasureText(w))) : bubble.Width * 0.8f;
        var raw = new List<string>();
        var current = "";
        foreach (var word in words)
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (paint.MeasureText(candidate) <= maxWidth) { current = candidate; continue; }
            if (current.Length > 0) raw.Add(current);
            current = "";
            if (chosen) { current = word; continue; }
            foreach (var ch in word)
            {
                if (current.Length > 0 && paint.MeasureText(current + ch + "-") > maxWidth) { raw.Add(current + "-"); current = ""; }
                current += ch;
            }
        }
        if (current.Length > 0) raw.Add(current);
        var lh = size * _style.LineSpacing;
        var height = raw.Count * lh;
        var top = vertical switch
        {
            TextVertical.Top => bubble.Y,
            TextVertical.Bottom => bubble.Bottom - height,
            _ => bubble.Y + bubble.Height / 2f - height / 2,
        };
        var axis = Axis(bubble, horizontal);
        var offset = BaselineOffset(paint, lh);
        var lines = raw.Select((t, i) =>
        {
            var w = paint.MeasureText(t);
            return new TextLine(t, axis - w * BeforeAxis(horizontal), top + i * lh + offset, w);
        }).ToList();
        return new TextLayout(size, lines, lh) { Overflows = true };
    }

    private (float L, float R)? EllipseSpan(Box b, float y0, float y1)
    {
        var cx = b.X + b.Width / 2f; var cy = b.Y + b.Height / 2f;
        var rx = b.Width / 2f * (1 - 2 * _style.PaddingX); var ry = b.Height / 2f * (1 - 2 * _style.PaddingY);
        // La ligne doit tenir sur toute sa hauteur : on prend la plus éloignée du centre.
        var dy = Math.Max(Math.Abs(y0 - cy), Math.Abs(y1 - cy)) / ry;
        if (dy >= 1) return null;
        var half = rx * (float)Math.Sqrt(1 - dy * dy);
        return (cx - half, cx + half);
    }

    /// <summary>Espace insécable avant « ! ? : ; » pour ne jamais les rejeter seuls en début de ligne.</summary>
    public static string KeepFrenchPunctuation(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @" +([!?:;»])", " $1")
            .Replace("« ", "« ");

    public void Dispose()
    {
        _fonts.Dispose();
        _titleFonts.Dispose();
        lock (_chosenFonts)
        {
            foreach (var fonts in _chosenFonts.Values) fonts.Dispose();
            _chosenFonts.Clear();
        }
    }
}
