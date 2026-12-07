using System.Collections.ObjectModel;
using AutoTrad.Core.Models;
using AutoTrad.Core.Pipeline;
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
    public string Name => Model.SourceArchive is { } cbz
        ? $"{Path.GetFileName(cbz)} ({Model.Parts?.Count ?? 0} images)"
        : Model.Parts is { Count: > 1 } parts
        ? $"{Path.GetFileName(parts[0].ImagePath)} → {Path.GetFileName(parts[^1].ImagePath)} ({parts.Count} images)"
        : Path.GetFileName(Model.ImagePath);
    public ObservableCollection<BubbleViewModel> Bubbles { get; } = new();

    [ObservableProperty] private bool _analyzed;

    public string Status
    {
        get
        {
            if (!Analyzed) return "à analyser";
            var active = Model.Bubbles.Where(b => !b.Skip).ToList();
            var edited = active.Count(b => b.Edited);
            var suffix = edited > 0 ? $" · {edited} à relire" : "";
            if (TranslationPipeline.NeedsTranslation(Model))
                return $"{active.Count} bulle(s), à traduire{suffix}";
            return $"{active.Count(b => b.Validated)}/{active.Count} validées{suffix}";
        }
    }

    public void Replace(PageDocument model)
    {
        Model = model;
        Reload();
    }

    /// <summary>Reconstruit la liste après un changement de structure (ajout, suppression, fusion).</summary>
    public void Reload()
    {
        Bubbles.Clear();
        foreach (var b in Model.Bubbles) Bubbles.Add(new BubbleViewModel(b));
        RefreshStatus();
    }

    public void RefreshStatus() => OnPropertyChanged(nameof(Status));
}
