using AutoTrad.App.ViewModels;
using Avalonia.Controls;

namespace AutoTrad.App.Views;

/// <summary>
/// Champ « Taille » d'une bulle : vide = automatique. Au premier clic sur + ou −, on part de la taille
/// automatique (un NumericUpDown ordinaire sauterait au minimum ou au maximum).
/// </summary>
public sealed class FontSizeBox : NumericUpDown
{
    protected override Type StyleKeyOverride => typeof(NumericUpDown);

    protected override void OnSpin(SpinEventArgs e)
    {
        if (Value is null && DataContext is BubbleViewModel bubble)
            SetCurrentValue(ValueProperty, bubble.AutoFontSize + (e.Direction == SpinDirection.Increase ? Increment : -Increment));
        else base.OnSpin(e);
    }
}
