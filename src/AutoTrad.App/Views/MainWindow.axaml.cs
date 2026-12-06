using AutoTrad.App.ViewModels;
using AutoTrad.Core.Models;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace AutoTrad.App.Views;

public partial class MainWindow : Window
{
    private enum DragKind { None, Move, Resize, Draw }

    private DragKind _drag;
    private BubbleViewModel? _dragBubble;
    private string _handle = "";
    private Point _dragStart;
    private Box _startBounds;
    private bool _moved;

    public MainWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
        AddHandler(KeyDownEvent, OnWindowKeyDown, handledEventsToo: false);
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

    /// <summary>Poignée d'angle : début de redimensionnement.</summary>
    private void OnHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: BubbleViewModel bubble, Tag: string handle }) return;
        _handle = handle;
        StartDrag(DragKind.Resize, bubble, e);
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
                vm.SetBounds(_dragBubble, Resize(_startBounds, _handle, dx, dy));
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
            vm.AddBubble(new Box((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height));
        }
        else if (_dragBubble is not null && (_moved || _drag == DragKind.Resize) && _dragBubble.Bounds != _startBounds)
        {
            vm.EndEdit(_dragBubble);
        }
        _drag = DragKind.None;
        _dragBubble = null;
        e.Pointer.Capture(null);
    }

    private static Box Resize(Box b, string handle, int dx, int dy)
    {
        int left = b.X, top = b.Y, right = b.Right, bottom = b.Bottom;
        if (handle.Contains('w')) left = Math.Min(left + dx, right - 12);
        if (handle.Contains('e')) right = Math.Max(right + dx, left + 12);
        if (handle.Contains('n')) top = Math.Min(top + dy, bottom - 12);
        if (handle.Contains('s')) bottom = Math.Max(bottom + dy, top + 12);
        return new Box(left, top, right - left, bottom - top);
    }

    private static Rect Normalize(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    /// <summary>Suppr / Échap sur l'image (jamais pendant la saisie d'un texte).</summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || FocusManager?.GetFocusedElement() is TextBox) return;
        switch (e.Key)
        {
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
