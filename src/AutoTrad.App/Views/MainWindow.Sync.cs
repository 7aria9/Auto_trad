using AutoTrad.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AutoTrad.App.Views;

/// <summary>
/// Synchronisation du défilement entre l'image et la liste de relecture.
/// Le côté que l'utilisateur manipule (molette, barre de défilement, clavier) entraîne l'autre ;
/// le défilement provoqué par la synchronisation n'est jamais renvoyé (pas de ping-pong).
/// Ne change ni la sélection ni le focus : pendant la saisie dans une carte, la liste ne suit pas
/// l'image (la carte en cours resterait hors de l'écran et perdrait le focus, et Suppr effacerait
/// alors une bulle) ; elle se recale dès qu'on clique sur l'image.
/// </summary>
public partial class MainWindow
{
    private enum ScrollSide { None, Image, List }

    /// <summary>Part de la hauteur visible laissée au-dessus d'une bulle amenée à l'écran.</summary>
    private const double ImageTopMargin = 0.12;

    private ScrollSide _scrollDriver;
    private ScrollViewer? _listScroller;
    private DispatcherTimer? _imageSyncTimer;
    private DispatcherTimer? _listSyncTimer;

    private void InitScrollSync()
    {
        // Qui mène : le dernier côté touché par l'utilisateur (y compris les événements déjà traités,
        // comme la molette consommée par le ScrollViewer ou un clic dans une zone de texte).
        foreach (var (control, side) in new (Control, ScrollSide)[] { (ImageScroller, ScrollSide.Image), (BubbleList, ScrollSide.List) })
        {
            control.AddHandler(PointerWheelChangedEvent, (_, _) => _scrollDriver = side, RoutingStrategies.Tunnel, handledEventsToo: true);
            control.AddHandler(PointerPressedEvent, (_, _) => _scrollDriver = side, RoutingStrategies.Tunnel, handledEventsToo: true);
            control.AddHandler(KeyDownEvent, (_, _) => _scrollDriver = side, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        // Retour sur l'image après une saisie : la liste se recale tout de suite.
        ImageScroller.GotFocus += (_, _) =>
        {
            if (_scrollDriver == ScrollSide.Image) Restart(_imageSyncTimer);
        };

        _imageSyncTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(90), DispatcherPriority.Background, (_, _) =>
        {
            _imageSyncTimer!.Stop();
            SyncListToImage();
        });
        _listSyncTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(90), DispatcherPriority.Background, (_, _) =>
        {
            _listSyncTimer!.Stop();
            SyncImageToList();
        });

        ImageScroller.ScrollChanged += (_, e) =>
        {
            if (_scrollDriver != ScrollSide.Image) return;
            if (e.OffsetDelta == default && e.ViewportDelta == default && e.ExtentDelta == default) return;
            Restart(_imageSyncTimer);
        };
        // ScrollChanged est routé : on ne garde que celui du ScrollViewer de la liste,
        // pas ceux des zones de texte des cartes.
        BubbleList.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) =>
        {
            if (e.Source != ListScroller || _scrollDriver != ScrollSide.List) return;
            if (e.OffsetDelta == default) return; // une carte qui grandit pendant la saisie ne compte pas
            Restart(_listSyncTimer);
        });
        // Clic sur une carte : la bulle correspondante est amenée à l'écran sur l'image.
        BubbleList.SelectionChanged += (_, _) =>
        {
            if (_scrollDriver == ScrollSide.List && BubbleList.SelectedItem is BubbleViewModel b && !IsFullyVisibleOnImage(b))
                ScrollImageTo(b);
        };
        // Clic dans une zone de texte d'une carte (qui ne la sélectionne pas) : même chose.
        BubbleList.GotFocus += (_, e) =>
        {
            if (_scrollDriver == ScrollSide.List && e.Source is Control { DataContext: BubbleViewModel b } && !IsFullyVisibleOnImage(b))
                ScrollImageTo(b);
        };
    }

    private static void Restart(DispatcherTimer? timer)
    {
        if (timer is null) return;
        timer.Stop();
        timer.Start();
    }

    private ScrollViewer? ListScroller =>
        _listScroller ??= BubbleList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    // ---------- Image → liste ----------

    /// <summary>
    /// La première bulle visible sur l'image (ordre de lecture) voit sa carte placée en haut de la liste.
    /// </summary>
    private void SyncListToImage()
    {
        if (Vm?.SelectedPage is not { Bubbles.Count: > 0 } page || IsEditingCard()) return;
        if (FirstVisibleBubble(page) is not { } first) return; // aucune bulle à l'écran : on ne touche à rien
        AlignCardToTop(page.Bubbles.IndexOf(first));
        // La bulle sélectionnée, si elle est à l'écran, garde sa carte visible elle aussi.
        if (Vm.SelectedBubble is { } selected && selected != first && IsFullyVisibleOnImage(selected))
            BubbleList.ScrollIntoView(selected);
    }

    private bool IsEditingCard() =>
        FocusManager?.GetFocusedElement() is Visual { } focused && focused.FindAncestorOfType<ListBox>() == BubbleList;

    /// <summary>Partie de l'image visible, en pixels de l'image (zoom et marges compris).</summary>
    private Rect? ImageViewport()
    {
        var vp = ImageScroller.Viewport;
        if (vp.Width <= 0 || vp.Height <= 0) return null;
        var a = ImageScroller.TranslatePoint(default, Overlay);
        var b = ImageScroller.TranslatePoint(new Point(vp.Width, vp.Height), Overlay);
        return a is { } p && b is { } q ? new Rect(p, q) : null;
    }

    private BubbleViewModel? FirstVisibleBubble(PageViewModel page)
    {
        if (ImageViewport() is not { } view) return null;
        BubbleViewModel? first = null;
        foreach (var b in page.Bubbles)
        {
            var center = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
            if (view.Contains(center) && (first is null || b.Index < first.Index)) first = b;
        }
        return first;
    }

    private void AlignCardToTop(int index)
    {
        if (index < 0 || ListScroller is not { } sv) return;
        var container = BubbleList.ContainerFromIndex(index);
        if (container is null)
        {
            // Carte pas encore créée (liste virtualisée) : on la fait apparaître, puis on l'aligne.
            BubbleList.ScrollIntoView(index);
            BubbleList.UpdateLayout();
            container = BubbleList.ContainerFromIndex(index);
        }
        if (container?.TranslatePoint(default, sv) is not { } pos) return;
        var dy = pos.Y - 4;
        if (Math.Abs(dy) < 2) return; // déjà en place : pas de saccade
        var max = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
        sv.Offset = sv.Offset.WithY(Math.Clamp(sv.Offset.Y + dy, 0, max));
    }

    // ---------- Liste → image ----------

    /// <summary>
    /// La carte en haut de la liste (ou la carte sélectionnée si elle est visible) : sa bulle est
    /// amenée à l'écran sur l'image si elle n'y est pas déjà entièrement.
    /// </summary>
    private void SyncImageToList()
    {
        if (ListScroller is not { } sv || Vm?.SelectedPage is null) return;
        var height = sv.Viewport.Height;
        BubbleViewModel? top = null, selected = null;
        double topY = double.MaxValue;
        foreach (var c in BubbleList.GetRealizedContainers())
        {
            if (c.DataContext is not BubbleViewModel b || !c.IsVisible || c.TranslatePoint(default, sv) is not { } pos) continue;
            var visible = Math.Min(pos.Y + c.Bounds.Height, height) - Math.Max(pos.Y, 0);
            if (visible < c.Bounds.Height / 2 && visible < height / 2) continue; // carte à peine visible
            if (pos.Y < topY) { topY = pos.Y; top = b; }
            if (b.IsSelected) selected = b;
        }
        var target = selected ?? top;
        if (target is not null && !IsFullyVisibleOnImage(target)) ScrollImageTo(target);
    }

    private bool IsFullyVisibleOnImage(BubbleViewModel b) =>
        ImageViewport() is { } view && view.Contains(new Rect(b.X, b.Y, b.Width, b.Height));

    /// <summary>Fait défiler l'image pour que la bulle soit en haut de la zone visible (et centrée si besoin).</summary>
    private void ScrollImageTo(BubbleViewModel b)
    {
        var vp = ImageScroller.Viewport;
        if (Overlay.TranslatePoint(new Point(b.X, b.Y), ImageScroller) is not { } tl
            || Overlay.TranslatePoint(new Point(b.X + b.Width, b.Y + b.Height), ImageScroller) is not { } br) return;
        var dy = tl.Y - vp.Height * ImageTopMargin;
        var dx = tl.X < 0 || br.X > vp.Width ? (tl.X + br.X - vp.Width) / 2 : 0;
        var max = new Vector(Math.Max(0, ImageScroller.Extent.Width - vp.Width), Math.Max(0, ImageScroller.Extent.Height - vp.Height));
        var o = ImageScroller.Offset;
        ImageScroller.Offset = new Vector(Math.Clamp(o.X + dx, 0, max.X), Math.Clamp(o.Y + dy, 0, max.Y));
        ImageScroller.UpdateLayout(); // positions à jour pour un éventuel second appel (sélection puis focus)
    }
}
