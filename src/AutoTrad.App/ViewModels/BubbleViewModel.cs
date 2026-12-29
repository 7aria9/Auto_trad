using AutoTrad.Core.Analysis;
using AutoTrad.Core.Models;
using AutoTrad.Core.Rendering;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoTrad.App.ViewModels;

/// <summary>Entrée de la liste des polices : police habituelle (Options) ou famille précise.</summary>
public sealed record FontChoice(string Label, TextFont Font, string? Family)
{
    public override string ToString() => Label; // affichage et recherche au clavier dans la liste
}

/// <summary>Enveloppe éditable d'une bulle : les modifications sont écrites directement dans le modèle.</summary>
public sealed partial class BubbleViewModel(Bubble model) : ObservableObject
{
    public Bubble Model { get; } = model;

    public int Index => Model.Index;
    public double X => Model.Bounds.X;
    public double Y => Model.Bounds.Y;
    public double Width => Model.Bounds.Width;
    public double Height => Model.Bounds.Height;

    public Box Bounds
    {
        get => Model.Bounds;
        set
        {
            if (Model.Bounds == value) return;
            Model.Bounds = value;
            OnPropertyChanged(nameof(X)); OnPropertyChanged(nameof(Y));
            OnPropertyChanged(nameof(Width)); OnPropertyChanged(nameof(Height));
            ContourChanged();
        }
    }

    /// <summary>
    /// Contour réel de la bulle, dans le repère du cadre ; null = rectangle (texte libre, cadre en cours de modification,
    /// bulle non reconnue).
    /// </summary>
    public Geometry? ContourGeometry
    {
        get
        {
            if (Model.Contour is not { Points: { } points } contour || !contour.Matches(Model)) return null;
            var geometry = new StreamGeometry();
            using var path = geometry.Open();
            path.BeginFigure(new Avalonia.Point(points[0].X, points[0].Y), isFilled: true);
            foreach (var (x, y) in points.Skip(1)) path.LineTo(new Avalonia.Point(x, y));
            path.EndFigure(isClosed: true);
            return geometry;
        }
    }

    public bool HasContour => Model.Contour is { Points: not null } contour && contour.Matches(Model);

    public void ContourChanged()
    {
        OnPropertyChanged(nameof(ContourGeometry));
        OnPropertyChanged(nameof(HasContour));
    }

    /// <summary>Rotation du cadre (degrés, sens horaire) pour un texte penché.</summary>
    public double Angle
    {
        get => Model.Angle;
        set
        {
            var a = Math.Round(RotatedPatch.NormalizeAngle(value), 1);
            if (Math.Abs(a) < 0.1) a = 0;
            if (Model.Angle == a) return;
            Model.Angle = a;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AngleValue));
            OnPropertyChanged(nameof(Rotation));
            ContourChanged();
        }
    }

    /// <summary>Rotation du cadre affiché sur l'image (autour de son centre).</summary>
    public ITransform Rotation => new RotateTransform(Model.Angle);

    /// <summary>Angle saisi dans la fiche de la bulle : le cadre est alors à relire.</summary>
    public decimal? AngleValue
    {
        get => (decimal)Math.Round(Model.Angle, 1);
        set
        {
            var before = Model.Angle;
            Angle = (double)(value ?? 0);
            if (Model.Angle == before) return;
            Edited = true;
            StyleChanged?.Invoke();
        }
    }

    public string SourceText
    {
        get => Model.SourceText;
        set { if (Model.SourceText != value) { Model.SourceText = value; OnPropertyChanged(); } }
    }

    public string TranslatedText
    {
        get => Model.TranslatedText;
        set { if (Model.TranslatedText != value) { Model.TranslatedText = value; OnPropertyChanged(); } }
    }

    public bool Validated
    {
        get => Model.Validated;
        set { if (Model.Validated != value) { Model.Validated = value; OnPropertyChanged(); } }
    }

    public bool Skip
    {
        get => Model.Skip;
        set { if (Model.Skip != value) { Model.Skip = value; OnPropertyChanged(); } }
    }

    /// <summary>Cadre modifié à la main : le texte est à relire.</summary>
    public bool Edited
    {
        get => Model.Edited;
        set { if (Model.Edited != value) { Model.Edited = value; OnPropertyChanged(); } }
    }

    /// <summary>Choix du style dans la liste : Auto (style détecté), Normal, Gras, Italique, Gras italique.</summary>
    public static string[] StyleChoices { get; } =
        Enum.GetValues<FontVariant>().Select(v => v.Label()).ToArray();

    /// <summary>Levé quand l'utilisateur change le style d'une bulle (pour rafraîchir l'aperçu).</summary>
    public static event Action? StyleChanged;

    public int StyleIndex
    {
        get => (int)Model.Style;
        set
        {
            if (value < 0 || (int)Model.Style == value) return;
            Model.Style = (FontVariant)value;
            OnPropertyChanged();
            StyleChanged?.Invoke();
        }
    }

    /// <summary>Type de cadre, dans l'ordre de <see cref="BubbleKind"/>.</summary>
    public static string[] KindChoices { get; } = ["Bulle", "Texte libre", "Auto"];

    public int KindIndex
    {
        get => (int)Model.Kind;
        set
        {
            if (value < 0 || (int)Model.Kind == value) return;
            Model.Kind = (BubbleKind)value;
            Model.KindChosen = Model.Kind != BubbleKind.Auto;
            Model.TextChannel = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsFreeText));
            ContourChanged();
            Edited = true; // à relire avec la bonne méthode
            StyleChanged?.Invoke();
        }
    }

    /// <summary>Contour de la traduction, dans l'ordre de <see cref="TextOutline"/>.</summary>
    public static string[] OutlineChoices { get; } = ["Auto", "Blanc", "Aucun"];

    public int OutlineIndex
    {
        get => (int)Model.Outline;
        set
        {
            if (value < 0 || (int)Model.Outline == value) return;
            Model.Outline = (TextOutline)value;
            OnPropertyChanged();
            StyleChanged?.Invoke();
        }
    }

    /// <summary>Effacement du texte d'origine, dans l'ordre de <see cref="EraseMethod"/>.</summary>
    public static string[] EraserChoices { get; } = ["Auto", "Fond uni", "LaMa", "OpenCV"];

    public int EraserIndex
    {
        get => (int)Model.Eraser;
        set
        {
            if (value < 0 || (int)Model.Eraser == value) return;
            Model.Eraser = (EraseMethod)value;
            OnPropertyChanged();
            StyleChanged?.Invoke();
        }
    }

    private static readonly FontChoice[] UsualFonts =
    [
        new("Par défaut", TextFont.Auto, null),
        new("Police des bulles", TextFont.Bubble, null),
        new("Police des titres", TextFont.Title, null),
    ];
    private static IReadOnlyList<FontChoice> _allFonts = UsualFonts;

    /// <summary>Familles proposées après les polices habituelles (au démarrage et après un passage dans les Options).</summary>
    public static void SetFontFamilies(IEnumerable<string> families) =>
        _allFonts = [.. UsualFonts, .. families.Select(f => new FontChoice(f, TextFont.Auto, f))];

    /// <summary>Polices au choix. Une police du projet absente de cet ordinateur reste affichée, signalée comme introuvable.</summary>
    public IReadOnlyList<FontChoice> FontChoices =>
        Model.FontFamily is null || FindFont() is not null ? _allFonts : [.. _allFonts, MissingFont()];

    private FontChoice? FindFont() =>
        _allFonts.FirstOrDefault(c => c.Family is not null && c.Family.Equals(Model.FontFamily, StringComparison.OrdinalIgnoreCase));

    private FontChoice MissingFont() => new(Model.FontFamily + " (introuvable)", TextFont.Auto, Model.FontFamily);

    public FontChoice? FontChoice
    {
        get => Model.FontFamily is null ? UsualFonts[(int)Model.Font] : FindFont() ?? MissingFont();
        set
        {
            // null : la liste vient d'être remplacée ou la fiche est recyclée, ce n'est pas un choix.
            if (value is null || value == FontChoice) return;
            Model.Font = value.Font;
            Model.FontFamily = value.Family;
            OnPropertyChanged();
            StyleChanged?.Invoke();
        }
    }

    /// <summary>Taille de la traduction en pixels ; vide = automatique.</summary>
    public decimal? FontSizeValue
    {
        get => Model.FontSize is { } size ? (decimal)size : null;
        set
        {
            var size = value is > 0 ? (double?)value : null;
            if (Model.FontSize == size) return;
            Model.FontSize = size;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasFontSize));
            StyleChanged?.Invoke();
        }
    }

    public bool HasFontSize => Model.FontSize is not null;

    /// <summary>Taille automatique, connue dès que la bulle a été écrite une fois (aperçu ou export).</summary>
    public string AutoFontSizeText => Model.RenderedFontSize > 0 ? $"Auto ({Model.RenderedFontSize:0})" : "Auto";

    /// <summary>Point de départ des boutons + et − quand la taille est automatique (20 si la bulle n'a pas encore été écrite).</summary>
    public decimal AutoFontSize => Model.RenderedFontSize > 0 ? (decimal)Math.Round(Model.RenderedFontSize) : 20;

    /// <summary>Retour à la taille automatique.</summary>
    [RelayCommand]
    private void ResetFontSize() => FontSizeValue = null;

    /// <summary>Un aperçu vient d'être calculé : la taille automatique affichée est à jour.</summary>
    public void RefreshRenderedSize() => OnPropertyChanged(nameof(AutoFontSizeText));

    /// <summary>Positions verticales, dans l'ordre de lecture (haut, milieu, bas).</summary>
    private static readonly TextVertical[] Verticals = [TextVertical.Top, TextVertical.Middle, TextVertical.Bottom];
    public static string[] VerticalChoices { get; } = ["Haut", "Milieu", "Bas"];

    public int VerticalIndex
    {
        get => Array.IndexOf(Verticals, Model.Vertical);
        set
        {
            if (value < 0 || Model.Vertical == Verticals[value]) return;
            Model.Vertical = Verticals[value];
            OnPropertyChanged();
            StyleChanged?.Invoke();
        }
    }

    /// <summary>Positions horizontales, dans l'ordre de lecture (gauche, centre, droite).</summary>
    private static readonly TextHorizontal[] Horizontals = [TextHorizontal.Left, TextHorizontal.Center, TextHorizontal.Right];
    public static string[] HorizontalChoices { get; } = ["Gauche", "Centre", "Droite"];

    public int HorizontalIndex
    {
        get => Array.IndexOf(Horizontals, Model.Horizontal);
        set
        {
            if (value < 0 || Model.Horizontal == Horizontals[value]) return;
            Model.Horizontal = Horizontals[value];
            OnPropertyChanged();
            StyleChanged?.Invoke();
        }
    }

    public bool IsFreeText => Model.Kind == BubbleKind.FreeText;

    public string DetectedStyleText => Model.DetectedStyle == FontVariant.Auto
        ? "style non détecté"
        : "détecté : " + Model.DetectedStyle.Label().ToLowerInvariant();

    [ObservableProperty] private bool _isSelected;

    /// <summary>Relit toutes les propriétés depuis le modèle (après une relecture OCR, par exemple).</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);
}
