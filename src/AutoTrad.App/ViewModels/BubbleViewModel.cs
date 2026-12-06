using AutoTrad.Core.Models;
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

    [ObservableProperty] private bool _isSelected;
}
