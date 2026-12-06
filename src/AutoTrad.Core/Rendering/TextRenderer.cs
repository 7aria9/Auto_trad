using AutoTrad.Core.Models;
using SkiaSharp;

namespace AutoTrad.Core.Rendering;

public sealed class TextStyle
{
    /// <summary>Chemin d'un fichier .ttf/.otf (police de BD conseillée). Sinon <see cref="FontFamily"/>.</summary>
    public string? FontPath { get; set; }
    public string FontFamily { get; set; } = "Comic Sans MS";
    public bool UpperCase { get; set; } = true;
    public float MinFontSize { get; set; } = 10;
    public float MaxFontSize { get; set; } = 42;
    public float LineSpacing { get; set; } = 1.1f;
    /// <summary>Marge intérieure de la bulle (fraction), les bulles étant souvent ovales.</summary>
    public float PaddingX { get; set; } = 0.14f;
    public float PaddingY { get; set; } = 0.16f;
    public string Color { get; set; } = "#000000";
    /// <summary>Contour blanc autour des lettres (0 = aucun), utile sur un fond mal effacé.</summary>
    public float StrokeWidth { get; set; } = 0;
}

public sealed record TextLayout(float FontSize, IReadOnlyList<string> Lines, float LineHeight);

/// <summary>Écrit le texte traduit centré dans la bulle, avec retour à la ligne et taille ajustée automatiquement.</summary>
public sealed class TextRenderer : IDisposable
{
    private readonly TextStyle _style;
    private readonly SKTypeface _typeface;

    public TextRenderer(TextStyle? style = null)
    {
        _style = style ?? new TextStyle();
        _typeface = (_style.FontPath is { Length: > 0 } p && File.Exists(p) ? SKTypeface.FromFile(p) : null)
                    ?? SKTypeface.FromFamilyName(_style.FontFamily, SKFontStyle.Bold)
                    ?? SKTypeface.Default;
    }

    public void Draw(SKCanvas canvas, Box bubble, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (_style.UpperCase) text = text.ToUpperInvariant();
        text = KeepFrenchPunctuation(text);

        var inner = InnerRect(bubble);
        var layout = Fit(text, inner.Width, inner.Height);

        using var fill = new SKPaint
        {
            IsAntialias = true, Typeface = _typeface, TextSize = layout.FontSize,
            Color = SKColor.Parse(_style.Color), Style = SKPaintStyle.Fill,
        };
        using var stroke = new SKPaint
        {
            IsAntialias = true, Typeface = _typeface, TextSize = layout.FontSize,
            Color = SKColors.White, Style = SKPaintStyle.Stroke,
            StrokeWidth = _style.StrokeWidth, StrokeJoin = SKStrokeJoin.Round,
        };

        var totalHeight = layout.LineHeight * layout.Lines.Count;
        var metrics = fill.FontMetrics;
        var y = inner.MidY - totalHeight / 2 - metrics.Ascent + (layout.LineHeight - (metrics.Descent - metrics.Ascent)) / 2;
        foreach (var line in layout.Lines)
        {
            var width = fill.MeasureText(line);
            var x = inner.MidX - width / 2;
            if (_style.StrokeWidth > 0) canvas.DrawText(line, x, y, stroke);
            canvas.DrawText(line, x, y, fill);
            y += layout.LineHeight;
        }
    }

    /// <summary>Espace insécable avant « ! ? : ; » pour ne jamais les rejeter seuls en début de ligne.</summary>
    public static string KeepFrenchPunctuation(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @" +([!?:;»])", "\u00A0$1")
            .Replace("« ", "«\u00A0");

    public SKRect InnerRect(Box b) => new(
        b.X + b.Width * _style.PaddingX, b.Y + b.Height * _style.PaddingY,
        b.Right - b.Width * _style.PaddingX, b.Bottom - b.Height * _style.PaddingY);

    /// <summary>Cherche la plus grande taille de police pour laquelle le texte tient dans le rectangle.</summary>
    public TextLayout Fit(string text, float maxWidth, float maxHeight)
    {
        TextLayout? best = null;
        float lo = _style.MinFontSize, hi = _style.MaxFontSize;
        while (hi - lo > 0.5f)
        {
            var size = (lo + hi) / 2;
            var layout = Wrap(text, size, maxWidth);
            if (layout is not null && layout.LineHeight * layout.Lines.Count <= maxHeight) { best = layout; lo = size; }
            else hi = size;
        }
        // Rien ne tient : on prend la taille minimale en coupant les mots si besoin (le texte déborde un peu).
        return best ?? Wrap(text, _style.MinFontSize, maxWidth, breakWords: true)!;
    }

    private TextLayout? Wrap(string text, float size, float maxWidth, bool breakWords = false)
    {
        using var font = new SKPaint { Typeface = _typeface, TextSize = size };
        var lines = new List<string>();
        var current = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (font.MeasureText(candidate) <= maxWidth) { current = candidate; continue; }
            if (current.Length > 0) lines.Add(current);
            if (font.MeasureText(word) <= maxWidth) { current = word; continue; }
            if (!breakWords) return null;
            // Mot trop long : on le coupe avec un tiret.
            current = "";
            foreach (var ch in word)
            {
                if (current.Length > 0 && font.MeasureText(current + ch + "-") > maxWidth) { lines.Add(current + "-"); current = ""; }
                current += ch;
            }
        }
        if (current.Length > 0) lines.Add(current);
        return new TextLayout(size, lines, size * _style.LineSpacing);
    }

    public void Dispose() => _typeface.Dispose();
}
