using AutoTrad.App.ViewModels;
using AutoTrad.App.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AutoTrad.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var vm = new MainViewModel(window);
            window.DataContext = vm;
            desktop.MainWindow = window;
            // Après l'affichage : l'ouverture peut poser une question (plusieurs images → une seule ?).
            var args = desktop.Args ?? [];
            window.Opened += (_, _) => vm.OpenFromArgs(args);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
