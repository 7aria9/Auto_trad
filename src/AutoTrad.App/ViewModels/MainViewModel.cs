using System.Collections.ObjectModel;
using AutoTrad.Core.Models;
using AutoTrad.Core.Pipeline;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoTrad.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly Window _window;
    private readonly AppSettings _settings;
    private TranslationPipeline? _pipeline;
    private string? _projectPath;

    public MainViewModel(Window window)
    {
        _window = window;
        _settings = AppSettings.Load();
        _translator = _settings.Translator;
        _targetLanguage = _settings.Translation.TargetLanguage;
    }

    public ObservableCollection<PageViewModel> Pages { get; } = new();
    public string[] Translators { get; } = ["claude", "deepl", "ollama", "manual"];

    [ObservableProperty] private PageViewModel? _selectedPage;
    [ObservableProperty] private BubbleViewModel? _selectedBubble;
    [ObservableProperty] private Bitmap? _displayedImage;
    [ObservableProperty] private bool _showPreview;
    [ObservableProperty] private string _translator;
    [ObservableProperty] private string _targetLanguage;
    [ObservableProperty] private double _zoom = 1.0;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsIdle))] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Ouvrez des images ou un dossier de chapitre pour commencer.";

    public bool IsIdle => !IsBusy;

    partial void OnSelectedPageChanged(PageViewModel? value) => _ = RefreshImageAsync();
    partial void OnShowPreviewChanged(bool value) => _ = RefreshImageAsync();
    partial void OnTranslatorChanged(string value)
    {
        _settings.Translator = value;
        if (_pipeline is not null)
        {
            try { _pipeline.Translator = PipelineFactory.CreateTranslator(_settings); }
            catch (Exception ex) { StatusText = ex.Message; }
        }
    }
    partial void OnTargetLanguageChanged(string value) => _settings.Translation.TargetLanguage = value;
    partial void OnSelectedBubbleChanged(BubbleViewModel? oldValue, BubbleViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
    }

    // ---------- Fichiers ----------

    /// <summary>Ouverture depuis la ligne de commande : un projet .json, ou des images / dossiers.</summary>
    public void OpenFromArgs(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return;
        if (args.Count == 1 && args[0].EndsWith(".json", StringComparison.OrdinalIgnoreCase)) LoadProject(args[0]);
        else AddPages(args);
    }

    [RelayCommand]
    private async Task OpenImagesAsync()
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choisir les pages à traduire",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Images") { Patterns = TranslationPipeline.ImageExtensions.Select(e => "*" + e).ToArray() }],
        });
        AddPages(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        var folders = await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choisir le dossier du chapitre" });
        AddPages(folders.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    private void AddPages(IEnumerable<string> paths)
    {
        try
        {
            foreach (var file in TranslationPipeline.ExpandInputs(paths))
                Pages.Add(new PageViewModel(new PageDocument { ImagePath = file }));
            SelectedPage ??= Pages.FirstOrDefault();
            StatusText = $"{Pages.Count} page(s) chargée(s). Cliquez sur « Analyser et traduire ».";
        }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    [RelayCommand]
    private async Task OpenProjectAsync()
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Ouvrir un projet",
            FileTypeFilter = [new FilePickerFileType("Projet AutoTrad") { Patterns = ["*.json"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        LoadProject(path);
    }

    private void LoadProject(string path)
    {
        Pages.Clear();
        foreach (var page in PageDocument.LoadProject(path)) Pages.Add(new PageViewModel(page) { Analyzed = true });
        _projectPath = path;
        SelectedPage = Pages.FirstOrDefault();
        StatusText = $"Projet ouvert : {path}";
    }

    [RelayCommand]
    private async Task SaveProjectAsync()
    {
        if (_projectPath is null)
        {
            var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Enregistrer le projet",
                SuggestedFileName = "projet.json",
                DefaultExtension = "json",
            });
            _projectPath = file?.TryGetLocalPath();
            if (_projectPath is null) return;
        }
        PageDocument.SaveProject(_projectPath, Pages.Select(p => p.Model));
        StatusText = $"Projet enregistré : {_projectPath}";
    }

    // ---------- Pipeline ----------

    private TranslationPipeline Pipeline => _pipeline ??= PipelineFactory.Create(_settings);

    [RelayCommand]
    private Task AnalyzeAllAsync() => RunBusyAsync(async () =>
    {
        var todo = Pages.Where(p => !p.Analyzed).ToList();
        for (var i = 0; i < todo.Count; i++)
        {
            StatusText = $"Page {i + 1}/{todo.Count} : {todo[i].Name}…";
            await AnalyzePageAsync(todo[i]);
        }
        StatusText = $"{todo.Count} page(s) analysée(s) et traduite(s). Relisez, corrigez et validez les bulles.";
    });

    [RelayCommand]
    private Task ReanalyzePageAsync() => RunBusyAsync(async () =>
    {
        if (SelectedPage is null) return;
        StatusText = $"Analyse de {SelectedPage.Name}…";
        await AnalyzePageAsync(SelectedPage);
        StatusText = $"{SelectedPage.Name} : {SelectedPage.Bubbles.Count} bulle(s).";
    });

    [RelayCommand]
    private Task RetranslatePageAsync() => RunBusyAsync(async () =>
    {
        if (SelectedPage is null) return;
        StatusText = $"Traduction de {SelectedPage.Name} avec {Pipeline.Translator.Name}…";
        await Pipeline.TranslateAsync(SelectedPage.Model, _settings.Translation);
        SelectedPage.Reload();
        StatusText = "Traduction terminée.";
    });

    private async Task AnalyzePageAsync(PageViewModel page)
    {
        var pipeline = Pipeline;
        var doc = await Task.Run(() => pipeline.Analyze(page.Model.ImagePath));
        await pipeline.TranslateAsync(doc, _settings.Translation);
        page.Replace(doc);
        page.Analyzed = true;
        page.RefreshStatus();
        if (page == SelectedPage) await RefreshImageAsync();
    }

    [RelayCommand]
    private void ValidatePage()
    {
        if (SelectedPage is null) return;
        foreach (var b in SelectedPage.Bubbles.Where(b => !b.Skip && !string.IsNullOrWhiteSpace(b.TranslatedText)))
            b.Validated = true;
        SelectedPage.RefreshStatus();
        _ = RefreshImageAsync();
    }

    [RelayCommand]
    private Task RefreshPreviewAsync()
    {
        SelectedPage?.RefreshStatus();
        return RefreshImageAsync();
    }

    [RelayCommand]
    private Task ExportAsync() => RunBusyAsync(async () =>
    {
        var folders = await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Dossier de sortie" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } output) return;
        var pipeline = Pipeline;
        var pages = Pages.Where(p => p.Analyzed).ToList();
        await Task.Run(() =>
        {
            foreach (var page in pages)
                pipeline.RenderToFile(page.Model, Path.Combine(output, Path.GetFileNameWithoutExtension(page.Model.ImagePath) + ".png"));
        });
        var pending = pages.Sum(p => p.Model.Bubbles.Count(b => !b.Skip && !b.Validated));
        StatusText = $"{pages.Count} page(s) exportée(s) dans {output}."
                     + (pending > 0 ? $" Attention : {pending} bulle(s) non validée(s) sont restées en anglais." : "");
    });

    // ---------- Affichage ----------

    private async Task RefreshImageAsync()
    {
        var page = SelectedPage;
        if (page is null) { DisplayedImage = null; return; }
        try
        {
            Bitmap bitmap;
            if (ShowPreview && page.Analyzed)
            {
                var pipeline = Pipeline;
                // L'aperçu montre aussi les bulles non validées, pour juger du rendu avant de valider.
                var png = await Task.Run(() => pipeline.RenderPng(page.Model, onlyValidated: false));
                bitmap = new Bitmap(new MemoryStream(png));
            }
            else
            {
                bitmap = new Bitmap(page.Model.ImagePath);
            }
            var old = DisplayedImage;
            DisplayedImage = bitmap;
            old?.Dispose();
        }
        catch (Exception ex) { StatusText = "Affichage impossible : " + ex.GetBaseException().Message; }
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await action(); }
        catch (Exception ex) { StatusText = "Erreur : " + ex.GetBaseException().Message; }
        finally { IsBusy = false; }
    }

    public void Dispose() => _pipeline?.Dispose();
}
