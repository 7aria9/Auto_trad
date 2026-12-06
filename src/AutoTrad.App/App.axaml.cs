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
            vm.OpenFromArgs(desktop.Args ?? []);
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
