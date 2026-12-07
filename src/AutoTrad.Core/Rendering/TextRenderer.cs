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

    /// <param name="fontFolders">Dossiers où chercher les fichiers de police (en plus des polices installées).</param>
    public TextRenderer(TextStyle? style = null, IEnumerable<string>? fontFolders = null)
    {
        _style = style ?? new TextStyle();
        _fonts = new FontLibrary(_style, fontFolders);
    }

    public FontLibrary Fonts => _fonts;

    public void Draw(SKCanvas canvas, Box bubble, string text, BubbleShape? shape = null, FontVariant variant = FontVariant.Regular)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var face = _fonts.Get(variant);
        var layout = Layout(text, bubble, shape, variant);

        using var fill = face.CreatePaint(layout.FontSize);
        fill.Color = SKColor.Parse(_style.Color);
        fill.Style = SKPaintStyle.Fill;
        using var stroke = face.CreatePaint(layout.FontSize);
        stroke.Color = SKColors.White;
        stroke.Style = SKPaintStyle.Stroke;
        stroke.StrokeWidth = _style.StrokeWidth;
        stroke.StrokeJoin = SKStrokeJoin.Round;
        foreach (var line in layout.Lines)
        {
            if (_style.StrokeWidth > 0) canvas.DrawText(line.Text, line.X, line.Baseline, stroke);
            canvas.DrawText(line.Text, line.X, line.Baseline, fill);
        }
    }

    /// <summary>Calcule la mise en page : taille de police et position de chaque ligne.</summary>
    public TextLayout Layout(string text, Box bubble, BubbleShape? shape = null, FontVariant variant = FontVariant.Regular)
    {
        var face = _fonts.Get(variant);
        if (_style.UpperCase) text = text.ToUpperInvariant();
        text = KeepFrenchPunctuation(text);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Func<float, float, (float L, float R)?> span = shape is not null
            ? shape.HorizontalSpan
            : (y0, y1) => EllipseSpan(bubble, y0, y1);
        var (top, bottom, centerY) = shape?.VerticalExtent()
            ?? (bubble.Y + bubble.Height * _style.PaddingY, bubble.Bottom - bubble.Height * _style.PaddingY, bubble.Y + bubble.Height / 2f);

        var maxSize = _style.MaxFontSize;
        if (shape is { LetterHeight: > 0 })
            maxSize = Math.Min(maxSize, (float)(shape.LetterHeight / 0.72 * _style.MaxScaleVsOriginal)); // hauteur des capitales ≈ 0,72 × taille
        maxSize = Math.Max(maxSize, _style.MinFontSize);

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
        return best
               ?? TryLayout(face, words, _style.MinFontSize, top, bottom, centerY, span)
               ?? ForcedLayout(face, words, bubble, centerY);
    }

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

    public void Dispose() => _fonts.Dispose();
}
