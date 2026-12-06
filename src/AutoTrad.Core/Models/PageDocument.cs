using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoTrad.Core.Models;

/// <summary>Rectangle en pixels dans l'image d'origine.</summary>
public readonly record struct Box(int X, int Y, int Width, int Height)
{
    [JsonIgnore] public int Right => X + Width;
    [JsonIgnore] public int Bottom => Y + Height;
    [JsonIgnore] public int Area => Math.Max(0, Width) * Math.Max(0, Height);

    public Box Inflate(int dx, int dy) => new(X - dx, Y - dy, Width + 2 * dx, Height + 2 * dy);

    public Box Clamp(int imageWidth, int imageHeight)
    {
        var x = Math.Clamp(X, 0, imageWidth);
        var y = Math.Clamp(Y, 0, imageHeight);
        var r = Math.Clamp(Right, 0, imageWidth);
        var b = Math.Clamp(Bottom, 0, imageHeight);
        return new Box(x, y, r - x, b - y);
    }

    public double IoU(Box other)
    {
        var ix = Math.Max(0, Math.Min(Right, other.Right) - Math.Max(X, other.X));
        var iy = Math.Max(0, Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y));
        var inter = (double)ix * iy;
        var union = Area + other.Area - inter;
        return union <= 0 ? 0 : inter / union;
    }
}

/// <summary>Une bulle de dialogue détectée, avec son texte d'origine et sa traduction.</summary>
public sealed class Bubble
{
    public int Index { get; set; }
    public Box Bounds { get; set; }
    public float Confidence { get; set; }
    public string SourceText { get; set; } = "";
    public string TranslatedText { get; set; } = "";
    /// <summary>Validée par l'utilisateur : seules les bulles validées sont réinsérées.</summary>
    public bool Validated { get; set; }
    /// <summary>Bulle ignorée (faux positif, onomatopée qu'on garde, etc.).</summary>
    public bool Skip { get; set; }
}

/// <summary>Une page (image) et toutes ses bulles : c'est l'unité de travail sauvegardée.</summary>
public sealed class PageDocument
{
    public string ImagePath { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public List<Bubble> Bubbles { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static void SaveProject(string path, IEnumerable<PageDocument> pages) =>
        File.WriteAllText(path, JsonSerializer.Serialize(pages.ToList(), JsonOptions));

    public static List<PageDocument> LoadProject(string path) =>
        JsonSerializer.Deserialize<List<PageDocument>>(File.ReadAllText(path), JsonOptions) ?? new();
}
