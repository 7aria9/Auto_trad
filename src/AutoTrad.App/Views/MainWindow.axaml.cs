using AutoTrad.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;

namespace AutoTrad.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
    }

    /// <summary>Clic sur un cadre de bulle dans l'image : on la sélectionne dans la liste de relecture.</summary>
    private void OnBubblePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: BubbleViewModel bubble } && DataContext is MainViewModel vm)
        {
            vm.SelectedBubble = bubble;
            BubbleList.ScrollIntoView(bubble);
        }
    }
}
