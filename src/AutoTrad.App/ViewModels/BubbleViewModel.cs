using AutoTrad.Core.Models;
using AutoTrad.Core.Rendering;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoTrad.App.ViewModels;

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

    /// <summary>Choix de la police dans la liste : Auto (style détecté), Normal, Gras, Italique, Gras italique.</summary>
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
            Model.TextChannel = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsFreeText));
            Edited = true; // à relire avec la bonne méthode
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
