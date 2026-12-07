using AutoTrad.App.ViewModels;
using AutoTrad.Core.Pipeline;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AutoTrad.App.Views;

public partial class OptionsWindow : Window
{
    public OptionsWindow() => InitializeComponent();

    private OptionsViewModel Vm => (OptionsViewModel)DataContext!;

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        try { Close(Vm.Save()); }
        catch (Exception ex) { Title = "Options — erreur : " + ex.Message; }
    }

    private async void OnBrowseTessdata(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Dossier contenant eng.traineddata" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) Vm.TessdataPath = path;
        Vm.RefreshStatuses();
    }

    private async void OnBrowseModel(object? sender, RoutedEventArgs e)
    {
        var path = await PickFile("Modèle de détection de bulles", "Modèle ONNX", "*.onnx");
        if (path is not null) Vm.BubbleModelPath = path;
        Vm.RefreshStatuses();
    }

    private async void OnBrowseFont(object? sender, RoutedEventArgs e)
    {
        var path = await PickFile("Police de caractères", "Polices", "*.ttf", "*.otf");
        if (path is not null) Vm.FontPath = path;
    }

    private void OnOpenFontFolder(object? sender, RoutedEventArgs e)
    {
        var folder = Vm.UserFontFolder;
        try
        {
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) { Title = "Options — " + folder + " : " + ex.Message; }
        Vm.RefreshStatuses();
    }

    private async Task<string?> PickFile(string title, string typeName, params string[] patterns)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            FileTypeFilter = [new FilePickerFileType(typeName) { Patterns = patterns }],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    /// <summary>Ouvre la fenêtre et retourne les nouveaux réglages, ou null si annulé.</summary>
    public static Task<AppSettings?> ShowAsync(Window owner, AppSettings current) =>
        new OptionsWindow { DataContext = new OptionsViewModel(current) }.ShowDialog<AppSettings?>(owner);
}
