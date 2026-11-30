using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using NicePrint.Core;
using Windows.Foundation;
using DRect = System.Drawing.RectangleF;

namespace NicePrint;

internal sealed partial class PreviewWindow
{
    private readonly Canvas resizeOverlay = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly Button fillPage = new() { Content = "Fill slot" };
    private readonly Button fillSide = new() { Content = "Fill this side" };
    private readonly Button resetPageSize = new() { Content = "Reset size" };
    private readonly TextBlock resizeHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private SheetPreview? resizePreview;
    private ResizeDrag? resizeDrag;

    private sealed class ResizeDrag(PreviewSlot slot, DRect start, Point origin, ResizeEdges edges, uint pointerId)
    {
        public PreviewSlot Slot { get; } = slot;
        public DRect Start { get; } = start;
        public Point Origin { get; } = origin;
        public ResizeEdges Edges { get; } = edges;
        public uint PointerId { get; } = pointerId;
        public DRect Current { get; set; } = start;
    }

    private UIElement CreateResizeControls()
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = "Manual page sizing", FontSize = 16 });
        panel.Children.Add(new TextBlock
        {
            Text = "Select an image or page on the preview. Drag its edges or corners to stretch it, or drag inside to move it. Fill stretches without cropping.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(fillPage);
        buttons.Children.Add(resetPageSize);
        panel.Children.Add(buttons);
        panel.Children.Add(fillSide);
        panel.Children.Add(resizeHint);
        fillPage.Click += async (_, _) => await RunAsync(() => ApplyPlacementAsync(false, false));
        fillSide.Click += async (_, _) => await RunAsync(() => ApplyPlacementAsync(true, false));
        resetPageSize.Click += async (_, _) => await RunAsync(() => ApplyPlacementAsync(false, true));
        return panel;
    }

    private UIElement CreateResizeSurface()
    {
        var surface = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        paperSurface = surface;
        surface.Background = ClassicBrush(255, 255, 255);
        surface.BorderBrush = ClassicBrush(100, 100, 100);
        surface.BorderThickness = new Thickness(1);
        surface.Children.Add(preview);
        surface.Children.Add(resizeOverlay);
        resizeOverlay.SizeChanged += (_, _) => DrawResizeOverlay();
        preview.SizeChanged += (_, _) => DrawResizeOverlay();
        resizeOverlay.PointerPressed += OnResizePressed;
        resizeOverlay.PointerMoved += OnResizeMoved;
        resizeOverlay.PointerReleased += OnResizeReleased;
        resizeOverlay.PointerCanceled += (_, _) => CancelResizeDrag();
        resizeOverlay.PointerCaptureLost += (_, _) => CancelResizeDrag();
        return surface;
    }

    private bool CanResize => !busy && previewReady && resizePreview is not null &&
        renderedOptions is { IsBypass: false };

    private PreviewSlot? SelectedResizeSlot()
    {
        if (resizePreview is { } current)
            foreach (var slot in current.Slots)
                if (slot.PageIndex == pages.SelectedIndex)
                    return slot;
        return null;
    }

    private void UpdateResizeControls()
    {
        bool enabled = CanResize;
        var selected = SelectedResizeSlot();
        resizeOverlay.IsHitTestVisible = enabled && !panMode;
        fillPage.IsEnabled = enabled && selected.HasValue;
        resetPageSize.IsEnabled = enabled && selected.HasValue && source[selected.Value.PageIndex].Placement.HasValue;
        fillSide.IsEnabled = enabled && resizePreview is { Slots.Length: > 0 };
        resizeHint.Text = !enabled ? "Available in layout modes after the preview is ready."
            : selected is { } slot ? $"Page {slot.PageIndex + 1} selected. Resizing stays inside its printable slot."
            : "Select a page on this side to resize it.";
        DrawResizeOverlay();
    }

    private void ClearResizePreview()
    {
        resizeDrag = null;
        resizePreview = null;
        resizeOverlay.ReleasePointerCaptures();
        resizeOverlay.Children.Clear();
    }

    private async Task ApplyPlacementAsync(bool wholeSide, bool reset)
    {
        if (resizePreview is not { } current || renderedOptions is not { IsBypass: false })
            return;
        if (wholeSide)
        {
            foreach (var slot in current.Slots)
                source.SetPlacement(slot.PageIndex, PagePlacement.Full);
        }
        else if (SelectedResizeSlot() is { } selected)
            source.SetPlacement(selected.PageIndex, reset ? null : PagePlacement.Full);
        else return;
        await ShowPageAsync(page);
    }

    // Map the exact raster-paper coordinate space through Image.Stretch=Uniform,
    // including letterboxing, layout centering and the ScrollViewer's zoom.
    private DRect MapToOverlay(DRect rectangle)
    {
        if (resizePreview is not { } current || preview.ActualWidth <= 0 || preview.ActualHeight <= 0)
            return DRect.Empty;
        double scale = Math.Min(preview.ActualWidth / current.CoordinateSize.Width,
            preview.ActualHeight / current.CoordinateSize.Height);
        var origin = preview.TransformToVisual(resizeOverlay).TransformPoint(new Point(0, 0));
        double x = origin.X + (preview.ActualWidth - current.CoordinateSize.Width * scale) / 2;
        double y = origin.Y + (preview.ActualHeight - current.CoordinateSize.Height * scale) / 2;
        return new DRect((float)(x + rectangle.X * scale), (float)(y + rectangle.Y * scale),
            (float)(rectangle.Width * scale), (float)(rectangle.Height * scale));
    }

    private void DrawResizeOverlay()
    {
        resizeOverlay.Children.Clear();
        if (panMode || !CanResize || SelectedResizeSlot() is not { } slot)
            return;
        var target = resizeDrag is { } drag ? PagePlacement.Resolve(drag.Current, slot.Content) : slot.Target;
        var bounds = MapToOverlay(target);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        var blue = new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue);
        var outline = new Rectangle { Width = bounds.Width, Height = bounds.Height,
            Stroke = blue, StrokeThickness = 1.5, IsHitTestVisible = false };
        Canvas.SetLeft(outline, bounds.Left);
        Canvas.SetTop(outline, bounds.Top);
        resizeOverlay.Children.Add(outline);
        foreach (float x in new[] { bounds.Left, bounds.Left + bounds.Width / 2, bounds.Right })
        foreach (float y in new[] { bounds.Top, bounds.Top + bounds.Height / 2, bounds.Bottom })
        {
            if (x == bounds.Left + bounds.Width / 2 && y == bounds.Top + bounds.Height / 2)
                continue;
            var handle = new Rectangle { Width = 9, Height = 9, Stroke = blue, StrokeThickness = 1.5,
                Fill = new SolidColorBrush(Microsoft.UI.Colors.White), IsHitTestVisible = false };
            Canvas.SetLeft(handle, x - 4.5);
            Canvas.SetTop(handle, y - 4.5);
            resizeOverlay.Children.Add(handle);
        }
    }

    private static bool Hit(DRect bounds, Point point, float padding = 0)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        bounds.Inflate(padding, padding);
        return bounds.Contains((float)point.X, (float)point.Y);
    }

    private void OnResizePressed(object sender, PointerRoutedEventArgs args)
    {
        if (!CanResize || resizePreview is not { } current || resizeDrag is not null)
            return;
        var pointer = args.GetCurrentPoint(resizeOverlay);
        if (pointer.Properties.IsRightButtonPressed || pointer.Properties.IsMiddleButtonPressed)
            return;
        var position = pointer.Position;
        PreviewSlot? hit = SelectedResizeSlot();
        if (hit is not { } selected || !Hit(MapToOverlay(selected.Target), position, 8))
        {
            hit = null;
            foreach (var candidate in current.Slots)
                if (Hit(MapToOverlay(candidate.Content), position))
                {
                    hit = candidate;
                    break;
                }
        }
        if (hit is not { } slot) return;
        pages.SelectedIndex = slot.PageIndex;
        UpdateResizeControls();
        args.Handled = true;
        var bounds = MapToOverlay(slot.Target);
        if (!Hit(bounds, position, 8)) return; // A click in unused slot space only selects the page.

        float horizontal = Math.Min(10, bounds.Width / 3);
        float vertical = Math.Min(10, bounds.Height / 3);
        ResizeEdges edges = ResizeEdges.Move;
        if (Math.Abs(position.X - bounds.Left) <= horizontal || position.X < bounds.Left)
            edges |= ResizeEdges.Left;
        else if (Math.Abs(position.X - bounds.Right) <= horizontal || position.X > bounds.Right)
            edges |= ResizeEdges.Right;
        if (Math.Abs(position.Y - bounds.Top) <= vertical || position.Y < bounds.Top)
            edges |= ResizeEdges.Top;
        else if (Math.Abs(position.Y - bounds.Bottom) <= vertical || position.Y > bounds.Bottom)
            edges |= ResizeEdges.Bottom;

        if (resizeOverlay.CapturePointer(args.Pointer))
            resizeDrag = new ResizeDrag(slot, PagePlacement.Normalize(slot.Target, slot.Content),
                position, edges, args.Pointer.PointerId);
    }

    private void OnResizeMoved(object sender, PointerRoutedEventArgs args)
    {
        if (resizeDrag is not { } drag || drag.PointerId != args.Pointer.PointerId)
            return;
        var bounds = MapToOverlay(drag.Slot.Content);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var position = args.GetCurrentPoint(resizeOverlay).Position;
        drag.Current = PagePlacement.Drag(drag.Start,
            (float)((position.X - drag.Origin.X) / bounds.Width),
            (float)((position.Y - drag.Origin.Y) / bounds.Height), drag.Edges);
        DrawResizeOverlay();
        args.Handled = true;
    }

    private async void OnResizeReleased(object sender, PointerRoutedEventArgs args)
    {
        if (resizeDrag is not { } drag || drag.PointerId != args.Pointer.PointerId)
            return;
        OnResizeMoved(sender, args);
        resizeDrag = null;
        resizeOverlay.ReleasePointerCapture(args.Pointer);
        args.Handled = true;
        // A simple selection click must not replace proportional automatic sizing.
        var end = args.GetCurrentPoint(resizeOverlay).Position;
        if (!CanResize || drag.Start == drag.Current ||
            (Math.Abs(end.X - drag.Origin.X) < 2 && Math.Abs(end.Y - drag.Origin.Y) < 2))
        {
            DrawResizeOverlay();
            return;
        }
        await RunAsync(async () =>
        {
            source.SetPlacement(drag.Slot.PageIndex, drag.Current);
            await ShowPageAsync(page);
        });
    }

    private void CancelResizeDrag()
    {
        if (resizeDrag is null) return;
        resizeDrag = null;
        DrawResizeOverlay();
    }
}
