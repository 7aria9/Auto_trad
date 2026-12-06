using System.Collections.ObjectModel;
using AutoTrad.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoTrad.App.ViewModels;

public sealed partial class PageViewModel : ObservableObject
{
    public PageViewModel(PageDocument model)
    {
        Model = model;
        Reload();
    }

    public PageDocument Model { get; private set; }
    public string Name => Path.GetFileName(Model.ImagePath);
    public ObservableCollection<BubbleViewModel> Bubbles { get; } = new();

    [ObservableProperty] private bool _analyzed;

    public string Status => !Analyzed ? "à analyser"
        : $"{Model.Bubbles.Count(b => b.Validated)}/{Model.Bubbles.Count(b => !b.Skip)} validées";

    public void Replace(PageDocument model)
    {
        Model = model;
        Reload();
    }

    public void Reload()
    {
        Bubbles.Clear();
        foreach (var b in Model.Bubbles) Bubbles.Add(new BubbleViewModel(b));
        RefreshStatus();
    }

    public void RefreshStatus() => OnPropertyChanged(nameof(Status));
}
