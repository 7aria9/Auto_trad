using AutoTrad.Core.Analysis;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using AutoTrad.App.Views;
using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Pipeline;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoTrad.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly Window _window;
    private AppSettings _settings;
    private TranslationPipeline? _pipeline;
    private string? _projectPath;

    public MainViewModel(Window window)
    {
        _window = window;
        _settings = AppSettings.Load();
        _translator = _settings.Translator;
        _targetLanguage = _settings.Translation.TargetLanguage;
        _darkTheme = _settings.Theme != "light";
        ApplyTheme(_darkTheme);
        StatusText = MissingSetupHint() ?? StatusText;
        LoadFontChoices();
        BubbleViewModel.StyleChanged += () =>
        {
            SelectedPage?.RefreshStatus();
            if (ShowPreview) _ = RefreshImageAsync();
            _ = RefreshContoursAsync(); // type ou angle changé dans la fiche
        };
    }

    public bool HasPages => Pages.Count > 0;

    public ObservableCollection<PageViewModel> Pages { get; } = new();
    public string[] Translators { get; } = ["claude", "deepl", "ollama", "manual"];

    [ObservableProperty] private PageViewModel? _selectedPage;
    [ObservableProperty] private BubbleViewModel? _selectedBubble;
    [ObservableProperty] private Bitmap? _displayedImage;
    [ObservableProperty] private bool _showPreview;
    [ObservableProperty] private string _translator;
    [ObservableProperty] private string _targetLanguage;
    [ObservableProperty] private double _zoom = 1.0;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsIdle), nameof(ShowBusySpinner))] private bool _isBusy;
    /// <summary>Rendu en cours (aperçu ou export) : barre d'avancement, texte et bouton Annuler.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowBusySpinner))] private bool _showProgress;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _progressText = "";
    public bool ShowBusySpinner => IsBusy && !ShowProgress;

    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _exportCts;
    [ObservableProperty] private string _statusText = "Ouvrez des images ou un dossier de chapitre pour commencer.";

    public bool IsIdle => !IsBusy;

    partial void OnSelectedPageChanged(PageViewModel? value)
    {
        _ = RefreshImageAsync();
        _ = RefreshContoursAsync();
    }
    partial void OnShowPreviewChanged(bool value) => _ = RefreshImageAsync();
    partial void OnTranslatorChanged(string value)
    {
        _settings.Translator = value;
        SaveSettingsQuietly();
        if (_pipeline is not null)
        {
            try { _pipeline.Translator = PipelineFactory.CreateTranslatorOrPlaceholder(_settings); }
            catch (Exception ex) { StatusText = ex.Message; }
        }
        StatusText = MissingSetupHint() ?? $"Moteur de traduction : {value}.";
    }
    partial void OnTargetLanguageChanged(string value)
    {
        _settings.Translation.TargetLanguage = value.Trim().ToUpperInvariant();
        SaveSettingsQuietly();
    }

    // ---------- Options ----------

    [RelayCommand]
    private async Task OpenOptionsAsync()
    {
        var updated = await Views.OptionsWindow.ShowAsync(_window, _settings);
        if (updated is null) return;
        _settings = updated;
        _pipeline?.Dispose();
        _pipeline = null; // recréé avec les nouveaux réglages au prochain usage
        LoadFontChoices(); // des polices ont pu être déposées dans le dossier
        Translator = _settings.Translator;
        TargetLanguage = _settings.Translation.TargetLanguage;
        StatusText = MissingSetupHint() ?? "Options enregistrées.";
        if (ShowPreview) await RefreshImageAsync();
    }

    /// <summary>Met à jour la liste des polices proposées dans chaque fiche.</summary>
    private void LoadFontChoices()
    {
        try { BubbleViewModel.SetFontFamilies(PipelineFactory.AvailableFonts(_settings)); }
        catch (Exception ex) { StatusText = "Liste des polices illisible : " + ex.Message; }
        foreach (var bubble in Pages.SelectMany(p => p.Bubbles)) bubble.Refresh();
    }

    /// <summary>Ce qui manque pour pouvoir traduire, ou null si tout est prêt.</summary>
    private string? MissingSetupHint()
    {
        var tessdataFound = File.Exists(Path.Combine(_settings.ResolvedTessdataPath, _settings.OcrLanguage + ".traineddata"));
        var paddleFound = PaddleOcrEngine.ModelsExist(_settings.ResolvedPaddleModelPath);
        if ((_settings.OcrEngine == "tesseract" && !tessdataFound) || (_settings.OcrEngine == "paddleocr" && !paddleFound && !tessdataFound))
            return "Données d'OCR introuvables : indiquez le dossier tessdata dans Options › Paramètres.";
        return _settings.Translator switch
        {
            _ when _settings.OcrEngine == "claude" && SecretStore.Get(SecretStore.AnthropicKey) is null => "La lecture par Claude nécessite votre clé Claude (Options › Paramètres).",
            "claude" when SecretStore.Get(SecretStore.AnthropicKey) is null => "Ajoutez votre clé Claude dans Options › Paramètres pour traduire.",
            "deepl" when SecretStore.Get(SecretStore.DeepLKey) is null => "Ajoutez votre clé DeepL dans Options › Paramètres pour traduire.",
            _ when !PipelineFactory.FontStatus(_settings).Found =>
                $"Police « {_settings.TextStyle.FontFamily} » introuvable : déposez ses fichiers .ttf dans le dossier des polices (Options › Rendu). Comic Neue est utilisée en attendant.",
            _ => null,
        };
    }

    private void SaveSettingsQuietly()
    {
        try { _settings.Save(); }
        catch (Exception ex) { StatusText = "Réglages non enregistrés : " + ex.Message; }
    }

    // ---------- Thème ----------

    [ObservableProperty] private bool _darkTheme;

    [RelayCommand]
    private void ToggleTheme() => DarkTheme = !DarkTheme;

    partial void OnDarkThemeChanged(bool value)
    {
        ApplyTheme(value);
        _settings.Theme = value ? "dark" : "light";
        SaveSettingsQuietly();
    }

    private static void ApplyTheme(bool dark)
    {
        if (Avalonia.Application.Current is { } app)
            app.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
    }

    [RelayCommand]
    private void Quit() => _window.Close();

    [RelayCommand]
    private void ZoomIn() => Zoom = Math.Min(3, Zoom * 1.25);

    [RelayCommand]
    private void ZoomOut() => Zoom = Math.Max(0.1, Zoom / 1.25);

    [RelayCommand]
    private void ZoomReset() => Zoom = 1;

    [RelayCommand]
    private void TogglePreview() => ShowPreview = !ShowPreview;
    partial void OnSelectedBubbleChanged(BubbleViewModel? oldValue, BubbleViewModel? newValue)
    {
        // Sélection depuis la liste de relecture : sélection simple.
        if (SelectedPage is null) return;
        foreach (var b in SelectedPage.Bubbles) b.IsSelected = b == newValue;
    }

    // ---------- Fichiers ----------

    /// <summary>Ouverture depuis la ligne de commande : un projet .json, ou des images / dossiers.</summary>
    public void OpenFromArgs(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return;
        if (args.Count == 1 && args[0].EndsWith(".json", StringComparison.OrdinalIgnoreCase)) LoadProject(args[0]);
        else _ = AddPagesAsync(args);
    }

    [RelayCommand]
    private async Task OpenImagesAsync()
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choisir les pages à traduire",
            SuggestedStartLocation = await StartFolderAsync(),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Images et chapitres .cbz") { Patterns = [.. TranslationPipeline.ImageExtensions.Select(e => "*" + e), "*" + CbzArchive.Extension] },
                new FilePickerFileType("Images") { Patterns = TranslationPipeline.ImageExtensions.Select(e => "*" + e).ToArray() },
                new FilePickerFileType("Chapitre .cbz") { Patterns = ["*" + CbzArchive.Extension] },
            ],
        });
        await AddPagesAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        var folders = await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choisir le dossier du chapitre",
            SuggestedStartLocation = await StartFolderAsync(),
        });
        await AddPagesAsync(folders.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    private async Task<IStorageFolder?> StartFolderAsync() =>
        _settings.LastFolder is { } dir && Directory.Exists(dir)
            ? await _window.StorageProvider.TryGetFolderFromPathAsync(dir)
            : null;

    private void RememberFolder(string path)
    {
        _settings.LastFolder = Directory.Exists(path) ? Path.GetDirectoryName(Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar)) ?? path
                                                      : Path.GetDirectoryName(Path.GetFullPath(path));
        SaveSettingsQuietly();
    }

    /// <summary>
    /// Ajoute des images. S'il y en a plusieurs, propose de les traiter comme une seule image mise bout à bout :
    /// une bulle coupée entre deux images est alors détectée en entier. L'export recoupe aux mêmes endroits.
    /// </summary>
    private async Task AddPagesAsync(IEnumerable<string> paths)
    {
        try
        {
            var list = paths.ToList();
            if (list.Count == 0) return;
            RememberFolder(list[0]);
            // Ouvert par-dessus une session terminée : l'aperçu (F6) masquait les cadres des nouvelles pages.
            ShowPreview = false;
            SelectedBubble = null;
            // Un .cbz est toujours traité comme une seule image : toutes ses pages bout à bout.
            foreach (var cbz in list.Where(CbzArchive.IsArchive))
            {
                StatusText = $"Ouverture de {Path.GetFileName(cbz)}…";
                var doc = await Task.Run(() => CbzArchive.Open(cbz, Path.Combine(AppSettings.UserDirectory, "cbz")));
                var page = new PageViewModel(doc);
                Pages.Add(page);
                SelectedPage = page;
                StatusText = $"{Path.GetFileName(cbz)} : {doc.Parts!.Count} images assemblées en une seule ({doc.Width} × {doc.Height} px). Cliquez sur « ① Analyser ».";
            }
            list = list.Where(p => !CbzArchive.IsArchive(p)).ToList();
            if (list.Count == 0) { OnPropertyChanged(nameof(HasPages)); return; }

            var files = TranslationPipeline.ExpandInputs(list);
            var merge = files.Count > 1 && await ChoiceDialog.AskAsync(_window, "Plusieurs images",
                $"{files.Count} images chargées. Faut-il les traiter comme une seule image ?\n\n" +
                "Oui : elles sont mises bout à bout, l'une sous l'autre dans l'ordre, et la détection se fait sur " +
                "l'ensemble (utile quand le texte d'une bulle continue sur l'image suivante). À l'export, l'image " +
                "est recoupée aux mêmes endroits, avec les noms d'origine.",
                "Une seule image", "Image par image") == true;

            if (merge)
            {
                StatusText = $"Assemblage de {files.Count} images…";
                var output = Path.Combine(AppSettings.UserDirectory, "fusions", PageStitcher.DefaultName(files));
                var doc = await Task.Run(() => PageStitcher.Stitch(files, output));
                var page = new PageViewModel(doc);
                Pages.Add(page);
                SelectedPage = page;
                StatusText = $"{files.Count} images assemblées en une seule ({doc.Width} × {doc.Height} px). Cliquez sur « ① Analyser ».";
            }
            else
            {
                PageViewModel? first = null;
                foreach (var file in files)
                {
                    var page = new PageViewModel(new PageDocument { ImagePath = file });
                    first ??= page;
                    Pages.Add(page);
                }
                // Afficher la première des nouvelles pages, pas l'ancienne page restée sélectionnée.
                if (first is not null) SelectedPage = first;
                StatusText = $"{Pages.Count} page(s) chargée(s). Cliquez sur « ① Analyser ».";
            }
            OnPropertyChanged(nameof(HasPages));
        }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    [RelayCommand]
    private async Task OpenProjectAsync()
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Ouvrir un projet",
            SuggestedStartLocation = await StartFolderAsync(),
            FileTypeFilter = [new FilePickerFileType("Projet AutoTrad") { Patterns = ["*.json"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        LoadProject(path);
    }

    private void LoadProject(string path)
    {
        Pages.Clear();
        foreach (var page in PageDocument.LoadProject(path)) Pages.Add(new PageViewModel(page) { Analyzed = true });
        OnPropertyChanged(nameof(HasPages));
        RememberFolder(path);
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

    /// <summary>Étape 1, gratuite : détecte les bulles et lit le texte, sans rien traduire.</summary>
    [RelayCommand]
    private Task AnalyzeAllAsync() => RunBusyAsync(async () =>
    {
        var todo = Pages.Where(p => !p.Analyzed).ToList();
        if (todo.Count > 0) ShowPreview = false; // après l'analyse on corrige les cadres : l'aperçu les masque
        if (todo.Count == 0)
        {
            StatusText = "Toutes les pages sont déjà analysées. Pour recommencer une page : Traduction › Réanalyser la page.";
            return;
        }
        for (var i = 0; i < todo.Count; i++)
        {
            StatusText = $"Analyse {i + 1}/{todo.Count} : {todo[i].Name}…";
            await AnalyzePageAsync(todo[i]);
        }
        StatusText = $"{todo.Count} page(s) analysée(s). Corrigez les cadres si besoin (supprimer, déplacer, redimensionner, dessiner), puis cliquez sur « Traduire ».";
    });

    [RelayCommand]
    private Task ReanalyzePageAsync() => RunBusyAsync(async () =>
    {
        if (SelectedPage is null) return;
        ShowPreview = false;
        StatusText = $"Analyse de {SelectedPage.Name}…";
        await AnalyzePageAsync(SelectedPage);
        StatusText = $"{SelectedPage.Name} : {SelectedPage.Bubbles.Count} bulle(s).";
    });

    private async Task AnalyzePageAsync(PageViewModel page)
    {
        var pipeline = Pipeline;
        var doc = await Task.Run(() => pipeline.Analyze(page.Model.ImagePath));
        doc.Parts = page.Model.Parts; // page fusionnée : garder les images d'origine pour l'export
        doc.SourceArchive = page.Model.SourceArchive;
        page.Replace(doc);
        page.Analyzed = true;
        page.RefreshStatus();
        if (page != SelectedPage) return;
        await RefreshImageAsync();
        await RefreshContoursAsync();
    }

    /// <summary>Étape 2, payante : traduit les bulles qui n'ont pas encore de traduction.</summary>
    [RelayCommand]
    private Task TranslateAllAsync() => RunBusyAsync(async () =>
    {
        // Cadres modifiés pas encore relus : on les relit d'abord (gratuit), pour traduire le bon texte.
        if (EditedBubbles().Count > 0) await RereadEditedAsync();
        var todo = Pages.Where(p => p.Analyzed && TranslationPipeline.NeedsTranslation(p.Model)).ToList();
        if (todo.Count == 0)
        {
            StatusText = Pages.Any(p => !p.Analyzed)
                ? "Analysez d'abord les pages (bouton « Analyser »)."
                : "Rien à traduire : toutes les bulles ont une traduction. Pour recommencer une page : Traduction › Retraduire la page.";
            return;
        }
        for (var i = 0; i < todo.Count; i++)
        {
            StatusText = $"Traduction {i + 1}/{todo.Count} : {todo[i].Name} avec {Pipeline.Translator.Name}…";
            await Pipeline.TranslateAsync(todo[i].Model, _settings.Translation, onlyMissing: true);
            todo[i].Reload();
        }
        StatusText = $"{todo.Count} page(s) traduite(s). Relisez, corrigez et validez les bulles.";
        if (ShowPreview) await RefreshImageAsync();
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

    /// <summary>
    /// Bouton de la fiche : traduit cette seule bulle (texte corrigé après la traduction, bulle oubliée),
    /// avec le moteur choisi et le reste de la page en contexte. Les autres bulles ne changent pas.
    /// </summary>
    [RelayCommand]
    private Task TranslateBubbleAsync(BubbleViewModel? bubble) => RunBusyAsync(async () =>
    {
        var page = Pages.FirstOrDefault(p => bubble is not null && p.Bubbles.Contains(bubble));
        if (bubble is null || page is null) return;
        var model = bubble.Model;
        // Cadre modifié pas encore relu : on le relit d'abord (gratuit), pour traduire le bon texte.
        if (model.Edited)
        {
            await RereadAsync(new[] { (page, new List<BubbleViewModel> { bubble }) });
            if (!page.Model.Bubbles.Contains(model)) return; // cadre trop petit, retiré à la relecture
        }
        if (string.IsNullOrWhiteSpace(model.SourceText))
        {
            StatusText = $"Bulle {model.Index} : pas de texte d'origine. Vérifiez le cadre ou saisissez le texte, puis recommencez.";
            return;
        }
        StatusText = $"Traduction de la bulle {model.Index} avec {Pipeline.Translator.Name}…";
        var done = await Pipeline.TranslateBubbleAsync(page.Model, model, _settings.Translation);
        // La relecture a pu reconstruire la liste : on retrouve la fiche à jour de la bulle.
        var vm = page.Bubbles.FirstOrDefault(b => b.Model == model);
        vm?.Refresh();
        page.RefreshStatus();
        if (page == SelectedPage && vm is not null) SelectBubble(vm, additive: false);
        StatusText = done
            ? $"Bulle {model.Index} traduite. Relisez-la puis cochez « Validée »."
            : $"Le moteur {Pipeline.Translator.Name} ne propose pas de traduction : saisissez-la à la main.";
        if (done && ShowPreview && page == SelectedPage) await RefreshImageAsync();
    });

    // ---------- Correction des cadres ----------

    [ObservableProperty] private bool _drawMode;

    [RelayCommand]
    private void ToggleDrawMode() => DrawMode = !DrawMode;

    partial void OnDrawModeChanged(bool value)
    {
        if (value) StatusText = "Tracez un rectangle autour de la bulle oubliée, même grossier : il s'ajuste à son bord. Un texte sur le dessin garde le rectangle.";
    }

    private IEnumerable<BubbleViewModel> SelectedBubbles =>
        SelectedPage?.Bubbles.Where(b => b.IsSelected) ?? [];

    /// <summary>Sélectionne une bulle ; avec <paramref name="additive"/> (Ctrl), l'ajoute à la sélection.</summary>
    public void SelectBubble(BubbleViewModel? bubble, bool additive)
    {
        if (SelectedPage is null) return;
        if (!additive)
            foreach (var b in SelectedPage.Bubbles) b.IsSelected = false;
        if (bubble is not null) bubble.IsSelected = !additive || !bubble.IsSelected;
        // Pas d'appel à OnSelectedBubbleChanged pour ne pas casser la multi-sélection.
        _selectedBubble = bubble is { IsSelected: true } ? bubble : SelectedBubbles.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedBubble));
    }

    /// <summary>Nouveau cadre pendant un déplacement ou un redimensionnement.</summary>
    public void SetBounds(BubbleViewModel bubble, Box box)
    {
        if (SelectedPage is null) return;
        bubble.Bounds = box.Clamp(SelectedPage.Model.Width > 0 ? SelectedPage.Model.Width : int.MaxValue,
                                  SelectedPage.Model.Height > 0 ? SelectedPage.Model.Height : int.MaxValue);
    }

    /// <summary>Nouvel angle pendant une rotation à la poignée.</summary>
    public void SetAngle(BubbleViewModel bubble, double angle) => bubble.Angle = angle;

    public void EndEdit(BubbleViewModel bubble)
    {
        bubble.Edited = true;
        SelectedPage?.RefreshStatus();
        StatusText = "Cadre modifié : cliquez sur « Relire le texte » pour relire la bulle.";
        _ = RefreshContoursAsync();
    }

    /// <summary>
    /// Rectangle tracé à la main : ajusté au bord de la bulle qu'il désigne (deux cadres pour une double bulle encadrée
    /// en entier), ou gardé tel quel s'il n'y a pas de bulle (texte libre).
    /// </summary>
    public async Task AddBubbleAsync(Box box)
    {
        if (SelectedPage is not { } page || box.Width < 12 || box.Height < 12) return;
        DrawMode = false;
        StatusText = "Recherche du bord de la bulle…";
        IReadOnlyList<Box> found = [];
        try { found = await Task.Run(() => _tracer.Snap(page.Model.ImagePath, box)); }
        catch (Exception ex) { StatusText = "Bord de la bulle introuvable : " + ex.GetBaseException().Message; }
        if (!Pages.Contains(page)) return; // page fermée entre-temps

        // Déjà encadrée : pas de doublon.
        var framed = found.Select(f => page.Bubbles.FirstOrDefault(b => !RotatedPatch.IsRotated(b.Angle) && b.Bounds.IoU(f) > 0.8)).ToList();
        var boxes = found.Where((_, i) => framed[i] is null).ToList();
        if (found.Count > 0 && boxes.Count == 0)
        {
            if (page == SelectedPage) SelectBubble(framed[0], additive: false);
            StatusText = $"Bulle {framed[0]!.Index} : elle a déjà un cadre, il est sélectionné.";
            return;
        }
        // Bulle reconnue : lue comme telle. Sinon le type (bulle ou texte libre) est décidé à la relecture.
        var added = (found.Count > 0
            ? boxes.Select(b => new Bubble { Bounds = b, Confidence = 1, Edited = true, Kind = BubbleKind.Bubble })
            : [new Bubble { Bounds = box, Confidence = 1, Edited = true, Kind = BubbleKind.Auto }]).ToList();
        page.Model.Bubbles.AddRange(added);
        page.Model.Renumber();
        page.Reload();
        if (page == SelectedPage)
            foreach (var model in added) SelectBubble(page.Bubbles.First(b => b.Model == model), additive: model != added[0]);
        StatusText = added.Count > 1
            ? $"{added.Count} bulles reconnues dans le tracé, un cadre chacune. Cliquez sur « Relire le texte » pour lire leur contenu."
            : found.Count > 0
                ? $"Bulle {added[0].Index} ajoutée et ajustée à son bord. Cliquez sur « Relire le texte » pour lire son contenu."
                : $"Cadre {added[0].Index} ajouté tel que tracé (pas de bulle reconnue). Cliquez sur « Relire le texte » pour lire son contenu.";
        await RefreshContoursAsync();
    }

    private readonly BubbleTracer _tracer = new();

    /// <summary>Calcule en arrière-plan le contour des bulles de la page affichée dont le cadre est nouveau ou a changé.</summary>
    private async Task RefreshContoursAsync()
    {
        if (SelectedPage is not { } page) return;
        var todo = page.Model.Bubbles.Where(b => b.Contour?.Matches(b) != true).ToList();
        if (todo.Count == 0) return;
        try
        {
            var frames = todo.Select(b => (b.Bounds, b.Angle, b.Kind)).ToList();
            var contours = await Task.Run(() => _tracer.Trace(page.Model.ImagePath, frames));
            for (var i = 0; i < todo.Count; i++)
            {
                if (!contours[i].Matches(todo[i])) continue; // cadre retouché pendant le calcul : refait à la fin de la retouche
                todo[i].Contour = contours[i];
                page.Bubbles.FirstOrDefault(b => b.Model == todo[i])?.ContourChanged();
            }
        }
        catch (Exception ex) { StatusText = "Contour des bulles indisponible : " + ex.GetBaseException().Message; }
    }

    [RelayCommand]
    private void DeleteBubbles()
    {
        if (SelectedPage is null) return;
        var selected = SelectedBubbles.Select(b => b.Model).ToList();
        if (selected.Count == 0) { StatusText = "Sélectionnez d'abord une bulle (clic sur son cadre)."; return; }
        SelectedPage.Model.Bubbles.RemoveAll(selected.Contains);
        SelectedPage.Model.Renumber();
        SelectedPage.Reload();
        StatusText = $"{selected.Count} bulle(s) supprimée(s).";
        if (ShowPreview) _ = RefreshImageAsync();
    }

    /// <summary>Fusionne les bulles sélectionnées (Ctrl+clic) en une seule, par exemple une bulle coupée en deux.</summary>
    [RelayCommand]
    private void MergeBubbles()
    {
        if (SelectedPage is null) return;
        var selected = SelectedBubbles.Select(b => b.Model).OrderBy(b => b.Index).ToList();
        if (selected.Count < 2) { StatusText = "Sélectionnez au moins deux bulles avec Ctrl+clic pour les fusionner."; return; }
        var merged = selected[0];
        // Bulles penchées du même angle : le cadre fusionné garde cet angle ; sinon il est droit.
        var angle = selected.All(b => Math.Abs(RotatedPatch.NormalizeAngle(b.Angle - merged.Angle)) < 1) ? merged.Angle : 0;
        merged.Bounds = RotatedPatch.Union(selected.Select(b => (b.Bounds, b.Angle)), angle);
        merged.Angle = angle;
        foreach (var other in selected.Skip(1)) SelectedPage.Model.Bubbles.Remove(other);
        merged.Edited = true;
        merged.TranslatedText = "";
        merged.Validated = false;
        SelectedPage.Model.Renumber();
        SelectedPage.Reload();
        SelectBubble(SelectedPage.Bubbles.First(b => b.Model == merged), additive: false);
        StatusText = $"{selected.Count} bulles fusionnées. Cliquez sur « Relire le texte ».";
        _ = RefreshContoursAsync();
    }

    /// <summary>Relit toutes les bulles modifiées (toutes pages), ou à défaut les bulles sélectionnées.</summary>
    [RelayCommand]
    private Task RereadAsync() => RunBusyAsync(async () =>
    {
        if (EditedBubbles().Count > 0) { await RereadEditedAsync(); return; }
        var page = SelectedPage;
        var selected = SelectedBubbles.ToList();
        if (page is null || selected.Count == 0)
        {
            StatusText = "Aucune bulle modifiée à relire. Sélectionnez une bulle pour la relire.";
            return;
        }
        await RereadAsync(new[] { (page, selected) });
    });

    private List<(PageViewModel Page, List<BubbleViewModel> Bubbles)> EditedBubbles() =>
        Pages.Where(p => p.Analyzed)
            .Select(p => (Page: p, Bubbles: p.Bubbles.Where(b => b.Edited).ToList()))
            .Where(x => x.Bubbles.Count > 0)
            .ToList();

    private Task RereadEditedAsync() => RereadAsync(EditedBubbles());

    private async Task RereadAsync(IEnumerable<(PageViewModel Page, List<BubbleViewModel> Bubbles)> work)
    {
        var pipeline = Pipeline;
        int total = 0, empty = 0, removed = 0;
        foreach (var (page, targets) in work.ToList())
        {
            StatusText = $"Lecture de {targets.Count} bulle(s) sur {page.Name}…";
            var models = targets.Select(t => t.Model).ToList();
            var before = page.Model.Bubbles.Count;
            await Task.Run(() => pipeline.Reread(page.Model, models));
            removed += before - page.Model.Bubbles.Count;
            total += targets.Count;
            empty += models.Count(m => page.Model.Bubbles.Contains(m) && string.IsNullOrWhiteSpace(m.SourceText));
            page.Reload();
            page.RefreshStatus();
        }
        _ = RefreshContoursAsync(); // le type a pu être décidé à la relecture
        StatusText = $"{total} bulle(s) relue(s)."
                     + (removed > 0 ? $" {removed} cadre(s) trop petit(s) retiré(s)." : "")
                     + (empty > 0 ? $" {empty} sans texte lisible : vérifiez le cadre ou saisissez le texte." : "");
        if (ShowPreview) await RefreshImageAsync();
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
        var folders = await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Dossier de sortie",
            SuggestedStartLocation = await StartFolderAsync(),
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } output) return;
        var pipeline = Pipeline;
        var pages = Pages.Where(p => p.Analyzed).ToList();
        using var cts = new CancellationTokenSource();
        _exportCts = cts;
        var count = 0;
        try
        {
            for (var i = 0; i < pages.Count; i++)
            {
                var index = i;
                var prefix = pages.Count > 1 ? $"Export page {i + 1}/{pages.Count} : " : "Export : ";
                var progress = new Progress<RenderProgress>(p => ShowRenderProgress(prefix + p.Step, (index + p.Fraction) / pages.Count));
                ShowRenderProgress(prefix + "préparation…", (double)i / pages.Count);
                var page = pages[i].Model;
                count += (await Task.Run(() => pipeline.Export(page, output, progress: progress, cancellationToken: cts.Token))).Count;
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = $"Export annulé ({count} image(s) déjà écrite(s) dans {output}).";
            return;
        }
        finally
        {
            _exportCts = null;
            HideRenderProgress();
        }
        var pending = pages.Sum(p => p.Model.Bubbles.Count(b => !b.Skip && !b.Validated));
        StatusText = $"{count} image(s) exportée(s) dans {output}."
                     + (pending > 0 ? $" Attention : {pending} bulle(s) non validée(s) sont restées en anglais." : "");
    });

    /// <summary>Arrête l'aperçu ou l'export en cours (entre deux bulles).</summary>
    [RelayCommand]
    private void CancelRender()
    {
        _exportCts?.Cancel();
        if (_previewCts is { } preview)
        {
            preview.Cancel();
            // Sans cela, l'aperçu serait relancé à la prochaine retouche : on revient à l'image d'origine.
            ShowPreview = false;
            StatusText = "Aperçu annulé : l'image d'origine est affichée. Relancez l'aperçu avec F6.";
        }
    }

    private void ShowRenderProgress(string text, double value)
    {
        ProgressText = text;
        ProgressValue = value;
        ShowProgress = true;
    }

    private void HideRenderProgress()
    {
        if (_previewCts is not null || _exportCts is not null) return;
        ShowProgress = false;
        ProgressValue = 0;
        ProgressText = "";
    }

    // ---------- Affichage ----------

    private async Task RefreshImageAsync()
    {
        var page = SelectedPage;
        // Un nouvel affichage remplace l'aperçu en cours de calcul.
        _previewCts?.Cancel();
        _previewCts = null;
        HideRenderProgress();
        if (page is null) { DisplayedImage = null; return; }
        CancellationTokenSource? cts = null;
        try
        {
            Bitmap bitmap;
            if (ShowPreview && page.Analyzed)
            {
                var pipeline = Pipeline;
                cts = new CancellationTokenSource();
                _previewCts = cts;
                var token = cts.Token;
                ShowRenderProgress("Aperçu : préparation…", 0);
                var progress = new Progress<RenderProgress>(p =>
                {
                    if (_previewCts == cts) ShowRenderProgress("Aperçu : " + p.Step, p.Fraction);
                });
                // L'aperçu montre aussi les bulles non validées, pour juger du rendu avant de valider.
                // Après une retouche, seules les bulles modifiées sont effacées et réécrites.
                bitmap = await Task.Run(() => ToBitmap(pipeline.RenderPreview(page.Model, progress, token)), token);
                if (_previewCts != cts) { bitmap.Dispose(); return; } // remplacé par un affichage plus récent
                foreach (var b in page.Bubbles) b.RefreshRenderedSize();
            }
            else
            {
                bitmap = new Bitmap(page.Model.ImagePath);
            }
            var old = DisplayedImage;
            DisplayedImage = bitmap;
            old?.Dispose();
        }
        catch (OperationCanceledException) { /* annulé, ou remplacé par un affichage plus récent */ }
        catch (Exception ex) { StatusText = "Affichage impossible : " + ex.GetBaseException().Message; }
        finally
        {
            if (cts is not null && _previewCts == cts)
            {
                _previewCts = null;
                HideRenderProgress();
            }
            cts?.Dispose();
        }
    }

    /// <summary>Image d'aperçu → bitmap affichable, sans passer par un PNG (lent sur les longues pages webtoon).</summary>
    private static WriteableBitmap ToBitmap(PreviewImage preview)
    {
        var bitmap = new WriteableBitmap(new PixelSize(preview.Width, preview.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = bitmap.Lock();
        var rowBytes = Math.Min(preview.RowBytes, buffer.RowBytes);
        for (var y = 0; y < preview.Height; y++)
            Marshal.Copy(preview.Pixels, y * preview.RowBytes, buffer.Address + y * buffer.RowBytes, rowBytes);
        return bitmap;
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await action(); }
        catch (Exception ex) { StatusText = "Erreur : " + ex.GetBaseException().Message; }
        finally { IsBusy = false; }
    }

    public void Dispose()
    {
        _pipeline?.Dispose();
        _tracer.Dispose();
    }
}
