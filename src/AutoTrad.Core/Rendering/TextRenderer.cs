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

    /// <param name="fontFolders">Dossiers où chercher les fichiers de police (en plus des polices installées).</param>
    public TextRenderer(TextStyle? style = null, IEnumerable<string>? fontFolders = null)
    {
        _style = style ?? new TextStyle();
        var folders = fontFolders?.ToList();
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

    /// <param name="font">Police : Auto (bulles pour une bulle, réglage des Options pour un texte libre), bulles ou titres.</param>
    /// <param name="outline">Contour : Auto (Options pour une bulle, original pour un texte libre), blanc ou aucun.</param>
    public void Draw(SKCanvas canvas, Box bubble, string text, BubbleShape? shape = null, FontVariant variant = FontVariant.Regular,
        string? sourceText = null, TextOutline outline = TextOutline.Auto, TextFont font = TextFont.Auto)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (shape?.Effect is { } effect)
        {
            var freeLayout = Layout(text, bubble, shape, variant, sourceText, font);
            var ratio = shape.LetterHeight > 0 ? (float)(freeLayout.FontSize * 0.72 / shape.LetterHeight) : 1f;
            DrawWithEffect(canvas, freeLayout, FontsFor(true, font).Get(variant), effect, Math.Clamp(ratio, 0.4f, 1.5f), outline);
            return;
        }
        var face = FontsFor(shape?.IsFreeText == true, font).Get(variant);
        var layout = Layout(text, bubble, shape, variant, sourceText, font);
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
        string? sourceText = null, TextFont font = TextFont.Auto)
    {
        var free = shape?.IsFreeText == true;
        var face = FontsFor(free, font).Get(variant);
        // Bulles : majuscules (style BD). Texte libre : même casse que l'original (« Heaven's Path » reste en casse titre).
        var upper = free
            ? sourceText is { Length: > 0 } src && src.Any(char.IsLetter) && !src.Any(char.IsLower)
            : _style.UpperCase;
        if (upper) text = text.ToUpperInvariant();
        text = KeepFrenchPunctuation(text);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Func<float, float, (float L, float R)?> span = shape is not null
            ? shape.HorizontalSpan
            : (y0, y1) => EllipseSpan(bubble, y0, y1);
        var (top, bottom, centerY) = shape?.VerticalExtent()
            ?? (bubble.Y + bubble.Height * _style.PaddingY, bubble.Bottom - bubble.Height * _style.PaddingY, bubble.Y + bubble.Height / 2f);

        // Texte libre : pas de plafond fixe, seule la taille d'origine compte (un titre peut être très grand).
        var maxSize = free ? Math.Max(_style.MaxFontSize, bubble.Height) : _style.MaxFontSize;
        if (shape is { LetterHeight: > 0 })
            maxSize = Math.Min(maxSize, (float)(shape.LetterHeight / 0.72 * _style.MaxScaleVsOriginal)); // hauteur des capitales ≈ 0,72 × taille
        maxSize = Math.Max(maxSize, _style.MinFontSize);

        var result = FitLayout(face, words, maxSize, top, bottom, centerY, span);
        if (result is not null) return result;

        // La forme mesurée ne laisse pas la place d'écrire (intérieur mal estimé : contour hérissé, dessin…) :
        // repli sur l'ellipse inscrite dans le cadre, centrée, plutôt que du texte minuscule au bord de la bulle.
        if (shape is not null && !free)
        {
            var frameTop = bubble.Y + bubble.Height * _style.PaddingY;
            var frameBottom = bubble.Bottom - bubble.Height * _style.PaddingY;
            var frameCenter = bubble.Y + bubble.Height / 2f;
            if (FitLayout(face, words, maxSize, frameTop, frameBottom, frameCenter, (y0, y1) => EllipseSpan(bubble, y0, y1)) is { } inFrame)
                return inFrame;
            centerY = frameCenter;
        }
        return ForcedLayout(face, words, bubble, centerY);
    }

    /// <summary>Plus grande taille (entre le minimum et <paramref name="maxSize"/>) qui tient dans la zone, ou null.</summary>
    private TextLayout? FitLayout(FontFace face, string[] words, float maxSize, float top, float bottom, float centerY,
        Func<float, float, (float L, float R)?> span)
    {
        TextLayout? best = null;
        float lo = _style.MinFontSize, hi = maxSize;
        if (TryLayout(face, words, hi, top, bottom, centerY, span) is { } atMax) return atMax;
        while (hi - lo > 0.5f)
        {
            var size = (lo + hi) / 2;
            var layout = TryLayout(face, words, size, top, bottom, centerY, span);
            if (layout is not null) { best = layout; lo = size; }
            else hi = size;
        }
        return best ?? TryLayout(face, words, _style.MinFontSize, top, bottom, centerY, span);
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

    /// <summary>Essaie de placer les mots à cette taille, avec 1, 2, 3… lignes centrées verticalement.</summary>
    private TextLayout? TryLayout(FontFace face, string[] words, float size, float top, float bottom, float centerY, Func<float, float, (float L, float R)?> span)
    {
        using var paint = face.CreatePaint(size);
        var lineHeight = size * _style.LineSpacing;
        var ascent = -paint.FontMetrics.Ascent;
        var capTop = size * 0.15f; // haut des capitales sous l'ascendante
        var maxLines = (int)((bottom - top) / lineHeight);

        for (var n = 1; n <= Math.Max(1, maxLines); n++)
        {
            var blockTop = Math.Max(top, centerY - n * lineHeight / 2);
            if (blockTop + n * lineHeight > bottom + 1) blockTop = bottom - n * lineHeight;
            if (blockTop < top - 1) return null;

            // Lignes équilibrées : on cherche la largeur utile la plus faible qui permet encore de tout placer,
            // pour éviter une première ligne pleine et une dernière ligne d'un seul mot.
            for (var fill = 0.55f; fill <= 1.001f; fill += 0.05f)
            {
                var lines = PlaceLines(words, paint, n, blockTop, lineHeight, capTop, ascent, fill, span);
                if (lines is not null) return new TextLayout(size, lines, lineHeight);
            }
        }
        return null;
    }

    private static List<TextLine>? PlaceLines(string[] words, SKPaint paint, int n, float blockTop, float lineHeight,
        float capTop, float ascent, float fill, Func<float, float, (float L, float R)?> span)
    {
        var lines = new List<TextLine>();
        var w = 0;
        for (var i = 0; i < n; i++)
        {
            var y0 = blockTop + i * lineHeight + capTop;
            var y1 = blockTop + (i + 1) * lineHeight;
            if (span(y0, y1) is not { } s) return null;
            var available = (s.R - s.L) * fill;
            var current = "";
            while (w < words.Length)
            {
                var candidate = current.Length == 0 ? words[w] : current + " " + words[w];
                if (paint.MeasureText(candidate) > available) break;
                current = candidate; w++;
            }
            if (current.Length == 0) return null;
            var width = paint.MeasureText(current);
            lines.Add(new TextLine(current, (s.L + s.R) / 2 - width / 2, blockTop + i * lineHeight + ascent * 0.92f, width));
        }
        return w == words.Length ? lines : null;
    }

    /// <summary>Dernier recours : taille minimale, mots coupés, le texte peut déborder un peu.</summary>
    private TextLayout ForcedLayout(FontFace face, string[] words, Box bubble, float centerY)
    {
        var size = _style.MinFontSize;
        using var paint = face.CreatePaint(size);
        var maxWidth = bubble.Width * 0.8f;
        var raw = new List<string>();
        var current = "";
        foreach (var word in words)
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (paint.MeasureText(candidate) <= maxWidth) { current = candidate; continue; }
            if (current.Length > 0) raw.Add(current);
            current = "";
            foreach (var ch in word)
            {
                if (current.Length > 0 && paint.MeasureText(current + ch + "-") > maxWidth) { raw.Add(current + "-"); current = ""; }
                current += ch;
            }
        }
        if (current.Length > 0) raw.Add(current);
        var lh = size * _style.LineSpacing;
        var top = centerY - raw.Count * lh / 2;
        var cx = bubble.X + bubble.Width / 2f;
        var lines = raw.Select((t, i) =>
        {
            var w = paint.MeasureText(t);
            return new TextLine(t, cx - w / 2, top + i * lh - paint.FontMetrics.Ascent * 0.92f, w);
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
    }
}
