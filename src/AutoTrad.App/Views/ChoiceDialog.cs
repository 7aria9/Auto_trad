using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AutoTrad.App.Views;

/// <summary>Petite fenêtre de question à deux réponses. Retourne true (premier bouton), false, ou null si fermée.</summary>
public sealed class ChoiceDialog : Window
{
    private ChoiceDialog(string title, string message, string yes, string no)
    {
        Title = title;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var yesButton = new Button { Content = yes, IsDefault = true, Classes = { "primary" }, MinWidth = 120 };
        var noButton = new Button { Content = no, IsCancel = true, MinWidth = 120 };
        yesButton.Click += (_, _) => Close(true);
        noButton.Click += (_, _) => Close(false);

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14 },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { noButton, yesButton },
                },
            },
        };
    }

    public static Task<bool?> AskAsync(Window owner, string title, string message, string yes, string no) =>
        new ChoiceDialog(title, message, yes, no).ShowDialog<bool?>(owner);
}
