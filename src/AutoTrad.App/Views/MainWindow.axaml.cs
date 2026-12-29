using AutoTrad.App.ViewModels;
using AutoTrad.Core.Models;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace AutoTrad.App.Views;

public partial class MainWindow : Window
{
    private enum DragKind { None, Move, Resize, Rotate, Draw }

    private DragKind _drag;
    private BubbleViewModel? _dragBubble;
    private string _handle = "";
    private Point _dragStart;
    private Box _startBounds;
    private double _startAngle;
    private bool _moved;

    public MainWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
        AddHandler(KeyDownEvent, OnWindowKeyDown, handledEventsToo: false);
        InitScrollSync();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    /// <summary>Clic sur un cadre : sélection (Ctrl = sélection multiple) et début de déplacement.</summary>
    private void OnBubblePressed(object? sender, PointerPressedEventArgs e)
    {
        if (Vm is not { } vm || sender is not Control { DataContext: BubbleViewModel bubble }) return;
        if (vm.DrawMode) return; // en mode dessin, le clic passe au calque
        var additive = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        vm.SelectBubble(bubble, additive);
        if (!additive) BubbleList.ScrollIntoView(bubble);
        ImageScroller.Focus(); // pas Overlay.Focus() : le ScrollViewer défilerait pour l'afficher
        if (!additive) StartDrag(DragKind.Move, bubble, e);
        e.Handled = true;
    }

    /// <summary>Poignée d'angle : début de redimensionnement ; poignée ronde du haut : rotation.</summary>
    private void OnHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: BubbleViewModel bubble, Tag: string handle }) return;
        _handle = handle;
        StartDrag(handle == "rot" ? DragKind.Rotate : DragKind.Resize, bubble, e);
        e.Handled = true;
    }

    /// <summary>Clic sur l'image hors des cadres : dessin d'une nouvelle bulle, ou désélection.</summary>
    private void OnOverlayPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Vm is not { } vm) return;
        ImageScroller.Focus(); // pas Overlay.Focus() : le ScrollViewer défilerait pour l'afficher
        if (!vm.DrawMode)
        {
            vm.SelectBubble(null, additive: false);
            return;
        }
        _dragStart = e.GetPosition(Overlay);
        _drag = DragKind.Draw;
        Canvas.SetLeft(DrawPreview, _dragStart.X);
        Canvas.SetTop(DrawPreview, _dragStart.Y);
        DrawPreview.Width = DrawPreview.Height = 0;
        DrawPreview.IsVisible = true;
        e.Pointer.Capture(Overlay);
        e.Handled = true;
    }

    private void StartDrag(DragKind kind, BubbleViewModel bubble, PointerPressedEventArgs e)
    {
        _drag = kind;
        _dragBubble = bubble;
        _dragStart = e.GetPosition(Overlay);
        _startBounds = bubble.Bounds;
        _startAngle = bubble.Angle;
        _moved = false;
        e.Pointer.Capture(Overlay);
    }

    private void OnOverlayMoved(object? sender, PointerEventArgs e)
    {
        if (_drag == DragKind.None || Vm is not { } vm) return;
        var p = e.GetPosition(Overlay);
        var dx = (int)Math.Round(p.X - _dragStart.X);
        var dy = (int)Math.Round(p.Y - _dragStart.Y);
        if (Math.Abs(dx) + Math.Abs(dy) >= 2) _moved = true;

        switch (_drag)
        {
            case DragKind.Draw:
                var r = Normalize(_dragStart, p);
                Canvas.SetLeft(DrawPreview, r.X);
                Canvas.SetTop(DrawPreview, r.Y);
                DrawPreview.Width = r.Width;
                DrawPreview.Height = r.Height;
                break;
            case DragKind.Move when _dragBubble is not null && _moved:
                vm.SetBounds(_dragBubble, _startBounds with { X = _startBounds.X + dx, Y = _startBounds.Y + dy });
                break;
            case DragKind.Resize when _dragBubble is not null:
                vm.SetBounds(_dragBubble, Resize(_startBounds, _startAngle, _handle, p.X - _dragStart.X, p.Y - _dragStart.Y));
                break;
            case DragKind.Rotate when _dragBubble is not null:
                vm.SetAngle(_dragBubble, RotationAngle(_startBounds, p, e.KeyModifiers.HasFlag(KeyModifiers.Shift)));
                break;
        }
    }

    private void OnOverlayReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (Vm is not { } vm || _drag == DragKind.None) return;
        if (_drag == DragKind.Draw)
        {
            var r = Normalize(_dragStart, e.GetPosition(Overlay));
            DrawPreview.IsVisible = false;
            _ = vm.AddBubbleAsync(new Box((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height));
        }
        else if (_dragBubble is not null && (_moved || _drag != DragKind.Move)
                 && (_dragBubble.Bounds != _startBounds || _dragBubble.Angle != _startAngle))
        {
            vm.EndEdit(_dragBubble);
        }
        _drag = DragKind.None;
        _dragBubble = null;
        e.Pointer.Capture(null);
    }

    /// <summary>
    /// Redimensionne par une poignée d'angle. Cadre pivoté : le déplacement de la souris est ramené
    /// dans le repère du cadre, et le coin opposé reste en place à l'écran.
    /// </summary>
    private static Box Resize(Box b, double angle, string handle, double dx, double dy)
    {
        var r = angle * Math.PI / 180;
        double c = Math.Cos(r), s = Math.Sin(r);
        var ldx = dx * c + dy * s;
        var ldy = -dx * s + dy * c;
        double left = -b.Width / 2.0, right = b.Width / 2.0, top = -b.Height / 2.0, bottom = b.Height / 2.0;
        if (handle.Contains('w')) left = Math.Min(left + ldx, right - 12);
        if (handle.Contains('e')) right = Math.Max(right + ldx, left + 12);
        if (handle.Contains('n')) top = Math.Min(top + ldy, bottom - 12);
        if (handle.Contains('s')) bottom = Math.Max(bottom + ldy, top + 12);
        // Nouveau centre : décalage du centre dans le repère du cadre, tourné vers l'image.
        double mx = (left + right) / 2, my = (top + bottom) / 2;
        var cx = b.X + b.Width / 2.0 + mx * c - my * s;
        var cy = b.Y + b.Height / 2.0 + mx * s + my * c;
        var w = (int)Math.Round(right - left);
        var h = (int)Math.Round(bottom - top);
        return new Box((int)Math.Round(cx - w / 2.0), (int)Math.Round(cy - h / 2.0), w, h);
    }

    /// <summary>
    /// Angle donné par la poignée de rotation (au-dessus du cadre) : direction du centre vers la souris.
    /// Arrondi au demi-degré, collé à 0° tout près de l'horizontale ; Maj = pas de 15°.
    /// </summary>
    private static double RotationAngle(Box b, Point p, bool snap15)
    {
        var cx = b.X + b.Width / 2.0;
        var cy = b.Y + b.Height / 2.0;
        var angle = Math.Atan2(p.Y - cy, p.X - cx) * 180 / Math.PI + 90;
        if (angle > 180) angle -= 360;
        if (snap15) return Math.Round(angle / 15) * 15;
        angle = Math.Round(angle * 2) / 2;
        return Math.Abs(angle) < 1.5 ? 0 : angle;
    }

    private static Rect Normalize(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    /// <summary>Suppr / Échap sur l'image (jamais pendant la saisie d'un texte).</summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || FocusManager?.GetFocusedElement() is TextBox) return;
        switch (e.Key)
        {
            case Key.Back when FocusManager?.GetFocusedElement() is ComboBox or ComboBoxItem:
                break; // recherche d'une police au clavier : ne pas supprimer la bulle
            case Key.Delete or Key.Back:
                vm.DeleteBubblesCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                vm.DrawMode = false;
                vm.SelectBubble(null, additive: false);
                e.Handled = true;
                break;
        }
    }
}
