using System.Text.Json;
using System.Text.Json.Serialization;
using AutoTrad.Core.Rendering;

namespace AutoTrad.Core.Models;

/// <summary>Rectangle en pixels dans l'image d'origine.</summary>
public readonly record struct Box(int X, int Y, int Width, int Height)
{
    [JsonIgnore] public int Right => X + Width;
    [JsonIgnore] public int Bottom => Y + Height;
    [JsonIgnore] public int Area => Math.Max(0, Width) * Math.Max(0, Height);

    public static Box Union(Box a, Box b)
    {
        var x = Math.Min(a.X, b.X); var y = Math.Min(a.Y, b.Y);
        return new Box(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }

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

/// <summary>Nature d'un cadre de texte.</summary>
public enum BubbleKind
{
    /// <summary>Bulle de dialogue : fond clair, texte noir.</summary>
    Bubble = 0,
    /// <summary>Texte libre sur le dessin (titre, nom de technique, narration) : couleurs et contour reproduits.</summary>
    FreeText = 1,
    /// <summary>Cadre dessiné à la main : bulle ou texte libre, décidé à la relecture.</summary>
    Auto = 2,
}

/// <summary>Contour autour du texte traduit, choisi bulle par bulle.</summary>
public enum TextOutline
{
    /// <summary>Bulle : contour blanc des Options. Texte libre : contour et halo du texte d'origine.</summary>
    Auto = 0,
    /// <summary>Contour blanc autour des lettres (lisible sur un dessin ou un fond mal effacé).</summary>
    White = 1,
    /// <summary>Aucun contour ni halo.</summary>
    None = 2,
}

/// <summary>Façon d'effacer le texte d'origine, choisie bulle par bulle.</summary>
public enum EraseMethod
{
    /// <summary>Fond uni : repeint. Sinon, la méthode des Options (LaMa par défaut).</summary>
    Auto = 0,
    /// <summary>Lettres repeintes d'une seule couleur, celle du fond autour d'elles.</summary>
    Flat = 1,
    /// <summary>Fond redessiné par LaMa.</summary>
    Lama = 2,
    /// <summary>Fond étalé par OpenCV : instantané, un peu flou.</summary>
    OpenCv = 3,
}

/// <summary>Famille de police utilisée pour écrire la traduction, choisie bulle par bulle.</summary>
public enum TextFont
{
    /// <summary>Bulle : police des bulles. Texte libre : police choisie dans les Options (police des titres par défaut).</summary>
    Auto = 0,
    /// <summary>Police des bulles (Komika Text par défaut).</summary>
    Bubble = 1,
    /// <summary>Police des titres (Komika Title par défaut).</summary>
    Title = 2,
}

/// <summary>Position verticale de la traduction dans le cadre.</summary>
public enum TextVertical
{
    Middle = 0,
    Top = 1,
    Bottom = 2,
}

/// <summary>Position horizontale de la traduction dans le cadre.</summary>
public enum TextHorizontal
{
    Center = 0,
    Left = 1,
    Right = 2,
}

/// <summary>
/// Contour d'une bulle pour un cadre donné. Il n'est valable que pour ce cadre : après une retouche, il est à recalculer.
/// </summary>
/// <param name="Points">Points relatifs au coin haut gauche du cadre avant rotation ; null = pas de bulle fermée, le cadre reste un rectangle.</param>
public sealed record BubbleContour(Box Bounds, double Angle, BubbleKind Kind, IReadOnlyList<(double X, double Y)>? Points)
{
    public bool Matches(Bubble b) => Bounds == b.Bounds && Angle == b.Angle && Kind == b.Kind;
}

/// <summary>Une bulle de dialogue détectée, avec son texte d'origine et sa traduction.</summary>
public sealed class Bubble
{
    public int Index { get; set; }
    public Box Bounds { get; set; }
    /// <summary>
    /// Rotation du cadre en degrés autour de son centre (positif = sens des aiguilles d'une montre),
    /// pour un texte penché. <see cref="Bounds"/> est le cadre avant rotation.
    /// </summary>
    public double Angle { get; set; }
    public float Confidence { get; set; }
    /// <summary>Contour réel de la bulle, pour l'affichage ; recalculé à partir de l'image, donc jamais enregistré.</summary>
    [JsonIgnore] public BubbleContour? Contour { get; set; }
    public string SourceText { get; set; } = "";
    public string TranslatedText { get; set; } = "";
    /// <summary>Validée par l'utilisateur : seules les bulles validées sont réinsérées.</summary>
    public bool Validated { get; set; }
    /// <summary>Bulle ignorée (faux positif, onomatopée qu'on garde, etc.).</summary>
    public bool Skip { get; set; }
    /// <summary>Cadre ajouté, déplacé ou redimensionné à la main : le texte est à relire.</summary>
    public bool Edited { get; set; }

    public BubbleKind Kind { get; set; } = BubbleKind.Bubble;
    /// <summary>Type choisi à la main dans la fiche : la relecture ne le change plus.</summary>
    public bool KindChosen { get; set; }
    /// <summary>Texte libre : couche de couleur qui isole les lettres (ex. « B+ »), trouvée à la lecture.</summary>
    public string? TextChannel { get; set; }

    /// <summary>Épaisseur relative du trait du texte d'origine (0 = non mesurée).</summary>
    public double TextWeight { get; set; }
    /// <summary>Inclinaison du texte d'origine (positive = penché à droite).</summary>
    public double TextSlant { get; set; }
    /// <summary>Style détecté sur le texte d'origine (gras, italique…).</summary>
    public FontVariant DetectedStyle { get; set; } = FontVariant.Auto;
    /// <summary>Style choisi à la main ; <see cref="FontVariant.Auto"/> = style détecté.</summary>
    public FontVariant Style { get; set; } = FontVariant.Auto;

    /// <summary>Contour autour de la traduction : Auto, blanc ou aucun.</summary>
    public TextOutline Outline { get; set; } = TextOutline.Auto;

    /// <summary>Effacement du texte d'origine : Auto, fond uni, LaMa ou OpenCV.</summary>
    public EraseMethod Eraser { get; set; } = EraseMethod.Auto;

    /// <summary>Police de la traduction : Auto, police des bulles ou police des titres.</summary>
    public TextFont Font { get; set; } = TextFont.Auto;
    /// <summary>Famille de police choisie pour cette bulle (ex. « Arial ») ; elle passe avant <see cref="Font"/>. Null = aucune.</summary>
    public string? FontFamily { get; set; }
    /// <summary>Taille de police choisie, en pixels de l'image ; null = calculée pour tenir dans la bulle.</summary>
    public double? FontSize { get; set; }
    /// <summary>Taille réellement utilisée au dernier rendu (0 = pas encore écrite), pour l'afficher dans la fiche.</summary>
    [JsonIgnore] public float RenderedFontSize { get; set; }

    /// <summary>Position verticale de la traduction dans le cadre : au milieu par défaut.</summary>
    public TextVertical Vertical { get; set; } = TextVertical.Middle;
    /// <summary>Position horizontale de la traduction dans le cadre : au centre par défaut.</summary>
    public TextHorizontal Horizontal { get; set; } = TextHorizontal.Center;

    /// <summary>Style réellement utilisé pour écrire la traduction.</summary>
    [JsonIgnore]
    public FontVariant EffectiveStyle =>
        Style != FontVariant.Auto ? Style : DetectedStyle == FontVariant.Auto ? FontVariant.Regular : DetectedStyle;
}

/// <summary>Une des images d'origine d'une page fusionnée (images mises bout à bout).</summary>
public sealed class PagePart
{
    public string ImagePath { get; set; } = "";
    /// <summary>Position et hauteur dans l'image fusionnée (px).</summary>
    public int Y { get; set; }
    public int Height { get; set; }
    /// <summary>Taille d'origine, retrouvée à l'export.</summary>
    public int OriginalWidth { get; set; }
    public int OriginalHeight { get; set; }
    /// <summary>Nom de l'image dans le .cbz d'origine (null hors archive).</summary>
    public string? EntryName { get; set; }
}

/// <summary>Une page (image) et toutes ses bulles : c'est l'unité de travail sauvegardée.</summary>
public sealed class PageDocument
{
    public string ImagePath { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public List<Bubble> Bubbles { get; set; } = new();
    /// <summary>Page fusionnée : les images d'origine, de haut en bas. Null pour une image seule.</summary>
    public List<PagePart>? Parts { get; set; }
    /// <summary>Fichier .cbz d'où viennent les images : l'export recrée alors un .cbz traduit.</summary>
    public string? SourceArchive { get; set; }

    /// <summary>Remet les bulles dans l'ordre de lecture (haut en bas, puis gauche à droite) et les renumérote.</summary>
    public void Renumber()
    {
        Bubbles = Bubbles.OrderBy(b => b.Bounds.Y).ThenBy(b => b.Bounds.X).ToList();
        for (var i = 0; i < Bubbles.Count; i++) Bubbles[i].Index = i + 1;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void SaveProject(string path, IEnumerable<PageDocument> pages) =>
        File.WriteAllText(path, JsonSerializer.Serialize(pages.ToList(), JsonOptions));

    public static List<PageDocument> LoadProject(string path) =>
        JsonSerializer.Deserialize<List<PageDocument>>(File.ReadAllText(path), JsonOptions) ?? new();
}
