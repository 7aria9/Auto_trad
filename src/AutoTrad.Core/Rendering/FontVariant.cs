namespace AutoTrad.Core.Rendering;

/// <summary>Variante de police d'une bulle. <see cref="Auto"/> = celle détectée sur le texte d'origine.</summary>
public enum FontVariant
{
    Auto = 0,
    Regular,
    Bold,
    Italic,
    BoldItalic,
}

public static class FontVariantExtensions
{
    public static bool IsBold(this FontVariant v) => v is FontVariant.Bold or FontVariant.BoldItalic;
    public static bool IsItalic(this FontVariant v) => v is FontVariant.Italic or FontVariant.BoldItalic;

    public static FontVariant From(bool bold, bool italic) =>
        (bold, italic) switch
        {
            (true, true) => FontVariant.BoldItalic,
            (true, false) => FontVariant.Bold,
            (false, true) => FontVariant.Italic,
            _ => FontVariant.Regular,
        };

    public static string Label(this FontVariant v) => v switch
    {
        FontVariant.Regular => "Normal",
        FontVariant.Bold => "Gras",
        FontVariant.Italic => "Italique",
        FontVariant.BoldItalic => "Gras italique",
        _ => "Auto",
    };
}
