using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NicePrint.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace NicePrint;

internal sealed partial class PreviewWindow
{
    private readonly ScrollViewer classicViewport = new();
    private Grid? paperSurface;
    private readonly TextBlock jobTable = new() { Text = "No documents", FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock paperStatus = new() { FontSize = 11 };
    private readonly TextBlock sheetStatus = new() { FontSize = 11 };
    private readonly TextBlock savedStatus = new() { FontSize = 11 };
    private readonly TextBlock zoomStatus = new() { FontSize = 11 };
    private readonly CheckBox duplexToggle = new() { Content = "Double-sided" };
    private readonly List<RadioButton> layoutRadios = [];
    private readonly List<Button> tabButtons = [];
    private readonly List<UIElement> tabPanels = [];
    private readonly Button zoomIn = new(), zoomOut = new(), fitView = new(), panTool = new(),
        selectTool = new(), noteTool = new(), gridTool = new(), undoTool = new(), fillTool = new(), deleteTool = new(),
        rotateTool = new(), duplicateTool = new(), saveTool = new();
    private bool syncingClassic;
    private bool panMode;

    private static SolidColorBrush ClassicBrush(byte r, byte g, byte b) =>
        new(Windows.UI.Color.FromArgb(255, r, g, b));

    private static void Compact(Control control)
    {
        control.FontSize = 11;
        control.MinHeight = 0;
        if (control is CheckBox || control is RadioButton)
        {
            control.Style = (Style)Application.Current.Resources[
                control is RadioButton ? "CompactRadioButton" : "CompactCheckBox"];
            control.Height = 19;
            control.Padding = new Thickness(0);
            control.Margin = new Thickness(0);
        }
        else if (control is Button)
        {
            control.Height = 22;
            control.Padding = new Thickness(4, 0, 4, 0);
        }
        else
        {
            control.MinHeight = 23;
            control.Padding = new Thickness(4, 1, 4, 1);
        }
    }

    private static void Tool(Button button, string glyph, string label, SolidColorBrush? ink = null)
    {
        button.Content = new FontIcon { FontFamily = new FontFamily("Segoe MDL2 Assets"), Glyph = glyph,
            FontSize = 20, Foreground = ink ?? ClassicBrush(36, 44, 75) };
        button.Width = 34;
        button.Height = 32;
        button.MinWidth = 0;
        button.MinHeight = 0;
        button.Padding = new Thickness(3);
        button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.BorderThickness = new Thickness(0);
        button.CornerRadius = new CornerRadius(2);
        ToolTipService.SetToolTip(button, label);
        AutomationProperties.SetName(button, label);
    }

    private static Border Rule() => new() { Width = 1, Height = 23,
        Background = ClassicBrush(168, 168, 168), Margin = new Thickness(3, 0, 3, 0) };

    private UIElement CreateClassicWorkspace()
    {
        var root = new Grid { RequestedTheme = ElementTheme.Light, Background = ClassicBrush(233, 233, 233) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Spacing = 1, Padding = new Thickness(5, 1, 5, 1) };
        var menu = new Button();
        Tool(menu, "\uE700", "Menu");
        var flyout = new MenuFlyout();
        void Menu(string label, Action action)
        {
            var entry = new MenuFlyoutItem { Text = label };
            entry.Click += (_, _) => action();
            flyout.Items.Add(entry);
        }
        Menu("Add files…", () => { if (open.IsEnabled) _ = RunAsync(OpenFileAsync); });
        Menu("Refresh printers", () => { if (refresh.IsEnabled) _ = RunAsync(RefreshPrintersAsync); });
        Menu("Fill selected page", () => { if (CanFillSelected) _ = RunAsync(() => ApplyPlacementAsync(false, false)); });
        Menu("Fill this side", () => { if (CanFillSide) _ = RunAsync(() => ApplyPlacementAsync(true, false)); });
        Menu("Reset selected page size", () => { if (CanResetSelected) _ = RunAsync(() => ApplyPlacementAsync(false, true)); });
        menu.Flyout = flyout;
        Tool(print, "\uE749", "Send to printer");
        Tool(open, "\uE838", "Add PDFs or images", ClassicBrush(219, 105, 22));
        Tool(saveTool, "\uE74E", "Save visible sheet as PNG", ClassicBrush(219, 105, 22));
        Tool(rotateTool, "\uE7AD", "Rotate paper orientation (portrait / landscape)");
        Tool(duplicateTool, "\uE8C8", "Repeat selected page");
        Tool(previous, "\uE72B", "Previous printed side");
        Tool(next, "\uE72A", "Next printed side");
        Tool(zoomIn, "\uE8A3", "Zoom in");
        Tool(zoomOut, "\uE71F", "Zoom out");
        Tool(fitView, "\uE740", "Fit whole paper to preview");
        Tool(gridTool, "\uE80A", "Choose page layout");
        var grids = new MenuFlyout();
        foreach (var (label, mode) in new (string, LayoutMode)[] {
            ("1 up", LayoutMode.One), ("2 up", LayoutMode.Two), ("2 across", LayoutMode.TwoAcross),
            ("2 stacked", LayoutMode.TwoStacked), ("4 up", LayoutMode.Four), ("8 up", LayoutMode.Eight),
            ("Booklet", LayoutMode.Booklet), ("2+1", LayoutMode.TwoPlusOne), ("1+2", LayoutMode.OnePlusTwo), ("Custom", LayoutMode.Custom) })
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += (_, _) => { if (!busy) layoutMode.SelectedIndex = (int)mode; };
            grids.Items.Add(item);
        }
        gridTool.Flyout = grids;
        Tool(undoTool, "\uE7A7", "Undo page removal");
        undoTool.Click += async (_, _) => { if (undo.IsEnabled) await RunAsync(RestorePageAsync); };
        Tool(panTool, "\uE7C9", "Hand tool — pan with scrollbars or touch");
        Tool(selectTool, "\uE7B0", "Select and resize page", ClassicBrush(33, 126, 37));
        Tool(noteTool, "\uE8D2", "Edit selected page note", ClassicBrush(33, 126, 37));
        Tool(fillTool, "\uE740", "Stretch selected page to fill its slot", ClassicBrush(33, 126, 37));
        fillTool.Click += async (_, _) => { if (CanFillSelected) await RunAsync(() => ApplyPlacementAsync(false, false)); };
        Tool(deleteTool, "\uE74D", "Remove selected page");
        deleteTool.Click += async (_, _) => { if (remove.IsEnabled) await RunAsync(RemovePageAsync); };
        foreach (var item in new UIElement[] { menu, Rule(), print, saveTool, open, Rule(), previous, next,
            Rule(), zoomIn, zoomOut, gridTool, fitView, Rule(), undoTool, Rule(), panTool, selectTool,
            noteTool, fillTool, deleteTool, duplicateTool, rotateTool })
            toolbar.Children.Add(item);
        root.Children.Add(new Border { Background = ClassicBrush(203, 203, 203), Child = new ScrollViewer {
            Content = toolbar, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled } });

        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        middle.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetRow(middle, 1);
        root.Children.Add(middle);

        var side = new Grid { Background = ClassicBrush(248, 248, 248) };
        side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(25) });
        side.RowDefinitions.Add(new RowDefinition());
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
        side.Children.Add(tabs);
        var layoutPanel = new StackPanel { Spacing = 0, Padding = new Thickness(3) };
        printers.Header = null;
        Compact(printers);
        var printerRow = new Grid { ColumnSpacing = 3 };
        printerRow.ColumnDefinitions.Add(new ColumnDefinition());
        printerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        printerRow.Children.Add(printers);
        refresh.Content = "…";
        Compact(refresh);
        ToolTipService.SetToolTip(refresh, "Refresh printers");
        AutomationProperties.SetName(refresh, "Refresh printers");
        Grid.SetColumn(refresh, 1);
        printerRow.Children.Add(refresh);
        layoutPanel.Children.Add(printerRow);
        Compact(duplexToggle);
        layoutPanel.Children.Add(duplexToggle);
        sides.Header = null;
        Compact(sides);
        layoutPanel.Children.Add(sides);
        copies.Header = null;
        Compact(copies);
        copies.Width = 100;
        var copyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        copyRow.Children.Add(new TextBlock { Text = "Copies:", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        copyRow.Children.Add(copies);
        layoutPanel.Children.Add(copyRow);
        var table = new StackPanel { Spacing = 1 };
        table.Children.Add(new TextBlock { Text = "Name / Pages", FontSize = 11 });
        table.Children.Add(jobTable);
        layoutPanel.Children.Add(new Border { BorderBrush = ClassicBrush(190, 190, 190), BorderThickness = new Thickness(1),
            Background = ClassicBrush(255, 255, 255), Padding = new Thickness(3), MinHeight = 40, Child = table });

        foreach (var (label, mode) in new (string, LayoutMode)[] {
            ("Bypass", LayoutMode.Bypass), ("1 up", LayoutMode.One), ("2 up", LayoutMode.Two),
            ("2 up — side by side", LayoutMode.TwoAcross), ("2 up — stacked", LayoutMode.TwoStacked),
            ("4 up", LayoutMode.Four), ("8 up", LayoutMode.Eight), ("Booklet", LayoutMode.Booklet),
            ("2+1 — two front, one back", LayoutMode.TwoPlusOne),
            ("1+2 — one front, two back", LayoutMode.OnePlusTwo), ("Custom", LayoutMode.Custom) })
        {
            var radio = new RadioButton { Content = label, GroupName = "NicePrintLayout", Tag = (int)mode, MinWidth = 0 };
            Compact(radio);
            radio.Checked += (_, _) => { if (!syncingClassic && !busy) layoutMode.SelectedIndex = (int)mode; };
            layoutRadios.Add(radio);
            layoutPanel.Children.Add(radio);
        }
        ConfigureGrid(frontGrid, "Front grid", frontColumns, frontRows);
        ConfigureGrid(backGrid, "Back grid", backColumns, backRows);
        layoutPanel.Children.Add(frontGrid);
        layoutPanel.Children.Add(backGrid);
        foreach (var check in new[] { grayscale, lighten, pageTags, borders, enlarge })
        {
            Compact(check);
            check.MinWidth = 0;
            layoutPanel.Children.Add(check);
        }
        borders.Content = "Borders";
        enlarge.Content = "Enlarge";
        foreach (var control in new Control[] { paper, tray, orientation, frontColumns, frontRows, backColumns, backRows })
            Compact(control);
        // Keep labels beside their choices instead of using tall stacked WinUI headers.
        foreach (var (label, choice) in new[] { ("Paper size", paper), ("Paper source", tray), ("Orientation", orientation) })
        {
            choice.Header = null;
            AutomationProperties.SetName(choice, label);
            var row = new Grid { ColumnSpacing = 4, Margin = new Thickness(0, 2, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(65) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = label, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(choice, 1);
            row.Children.Add(choice);
            layoutPanel.Children.Add(row);
        }
        layoutSummary.FontSize = 11;
        layoutPanel.Children.Add(layoutSummary);

        var notesPanel = new StackPanel { Padding = new Thickness(3), Spacing = 3 };
        notesPanel.Children.Add(new TextBlock { Text = "Note on selected page", FontSize = 12 });
        Compact(note);
        Compact(applyNote);
        notesPanel.Children.Add(note);
        notesPanel.Children.Add(applyNote);
        notesPanel.Children.Add(new TextBlock { Text = "Select a page on the paper or in Jobs.", FontSize = 11, TextWrapping = TextWrapping.Wrap });
        foreach (var control in new Control[] { moveUp, moveDown, remove, undo })
            Compact(control);

        var content = new Grid();
        Grid.SetRow(content, 1);
        side.Children.Add(content);
        foreach (var (label, panel) in new (string, UIElement)[] {
            ("Layout", new ScrollViewer { Content = layoutPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }),
            ("Jobs", CreatePagePanel()),
            ("Notes", new ScrollViewer { Content = notesPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }) })
        {
            int index = tabButtons.Count;
            var button = new Button { Content = label, FontSize = 12, Padding = new Thickness(6, 1, 6, 1),
                MinHeight = 22, MinWidth = 0, CornerRadius = new CornerRadius(0) };
            button.Click += (_, _) => ShowClassicTab(index);
            tabButtons.Add(button);
            tabPanels.Add(panel);
            tabs.Children.Add(button);
            content.Children.Add(panel);
        }
        ShowClassicTab(0);
        middle.Children.Add(new Border { BorderBrush = ClassicBrush(199, 199, 199),
            BorderThickness = new Thickness(0, 0, 1, 0), Child = side });

        classicViewport.Content = CreateResizeSurface();
        classicViewport.Background = ClassicBrush(233, 233, 233);
        classicViewport.HorizontalContentAlignment = HorizontalAlignment.Center;
        classicViewport.VerticalContentAlignment = VerticalAlignment.Center;
        classicViewport.HorizontalScrollMode = ScrollMode.Enabled;
        classicViewport.VerticalScrollMode = ScrollMode.Enabled;
        classicViewport.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        classicViewport.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        classicViewport.ZoomMode = ZoomMode.Enabled;
        classicViewport.MinZoomFactor = 1;
        classicViewport.MaxZoomFactor = 4;
        classicViewport.SizeChanged += (_, _) => FitPreviewSurface();
        classicViewport.ViewChanged += (_, _) => UpdateClassicStatus();
        classicViewport.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnPreviewWheel), true);
        Grid.SetColumn(classicViewport, 1);
        middle.Children.Add(classicViewport);
        preview.MaxWidth = double.PositiveInfinity;
        preview.MaxHeight = double.PositiveInfinity;

        var footer = new Grid { Background = ClassicBrush(245, 245, 245), Padding = new Thickness(5, 3, 5, 3), ColumnSpacing = 8 };
        foreach (var field in new[] { counter, paperStatus, sheetStatus, savedStatus, zoomStatus })
        {
            int column = footer.ColumnDefinitions.Count;
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            field.FontSize = 11;
            Grid.SetColumn(field, column);
            footer.Children.Add(field);
        }
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        status.FontSize = 11;
        Grid.SetRow(status, 1);
        Grid.SetColumnSpan(status, 5);
        footer.Children.Add(status);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        duplexToggle.Checked += (_, _) => { if (!syncingClassic && !busy && sides.SelectedIndex == 0) sides.SelectedIndex = 1; };
        duplexToggle.Unchecked += (_, _) => { if (!syncingClassic && !busy) sides.SelectedIndex = 0; };
        zoomIn.Click += (_, _) => ZoomBy(1.25f);
        zoomOut.Click += (_, _) => ZoomBy(.8f);
        fitView.Click += (_, _) => classicViewport.ChangeView(0, 0, 1, true);
        panTool.Click += (_, _) => SetPanMode(true);
        selectTool.Click += (_, _) => SetPanMode(false);
        noteTool.Click += (_, _) => { ShowClassicTab(2); note.Focus(FocusState.Programmatic); };
        saveTool.Click += async (_, _) => await RunAsync(ExportSideAsync);
        rotateTool.Click += async (_, _) => await RunAsync(RotateSheetAsync);
        duplicateTool.Click += async (_, _) => await RunAsync(DuplicateSelectedAsync);
        SetPanMode(false);
        return root;
    }

    private void ShowClassicTab(int index)
    {
        for (int i = 0; i < tabPanels.Count; i++)
        {
            tabPanels[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
            tabButtons[i].Background = i == index ? ClassicBrush(255, 255, 255) : ClassicBrush(229, 229, 229);
        }
    }

    private void SetPanMode(bool value)
    {
        panMode = value;
        panTool.Background = value ? ClassicBrush(255,255,255) : ClassicBrush(203,203,203);
        selectTool.Background = value ? ClassicBrush(203,203,203) : ClassicBrush(255,255,255);
        UpdateResizeControls();
    }

    private void FitPreviewSurface()
    {
        if (paperSurface is null || resizePreview is not { } sheet) return;
        double w = classicViewport.ActualWidth - 24, h = classicViewport.ActualHeight - 24;
        if (w <= 0 || h <= 0) return;
        double scale = Math.Min(w / sheet.CoordinateSize.Width, h / sheet.CoordinateSize.Height);
        paperSurface.Width = Math.Max(1, sheet.CoordinateSize.Width * scale);
        paperSurface.Height = Math.Max(1, sheet.CoordinateSize.Height * scale);
    }

    private void ZoomBy(float factor) =>
        classicViewport.ChangeView(null, null, Math.Clamp(classicViewport.ZoomFactor * factor, 1f, 4f), true);

    private void UpdateClassicControls()
    {
        syncingClassic = true;
        try
        {
            foreach (var radio in layoutRadios)
            {
                radio.IsChecked = (int)radio.Tag == layoutMode.SelectedIndex;
                radio.IsEnabled = !busy;
            }
            duplexToggle.IsChecked = sides.SelectedIndex > 0 || layoutMode.SelectedIndex == (int)LayoutMode.Booklet;
            duplexToggle.IsEnabled = sides.IsEnabled && !IsAsymmetricPreset((LayoutMode)layoutMode.SelectedIndex);
            sides.Visibility = duplexToggle.IsChecked == true && layoutMode.SelectedIndex != (int)LayoutMode.Booklet
                ? Visibility.Visible : Visibility.Collapsed;
            undoTool.IsEnabled = undo.IsEnabled;
            deleteTool.IsEnabled = remove.IsEnabled;
            noteTool.IsEnabled = note.IsEnabled;
            fillTool.IsEnabled = CanFillSelected;
            gridTool.IsEnabled = !busy;
            duplicateTool.IsEnabled = !busy && pages.SelectedIndex >= 0;
            rotateTool.IsEnabled = !busy && previewReady && orientation.IsEnabled;
            saveTool.IsEnabled = previewReady && !busy;
            zoomIn.IsEnabled = zoomOut.IsEnabled = fitView.IsEnabled = previewReady && !busy;
            panTool.IsEnabled = selectTool.IsEnabled = previewReady && !busy;
        }
        finally { syncingClassic = false; }
        UpdateClassicStatus();
    }

    private async Task RotatePageAsync(int selected, int direction)
    {
        if (selected < 0 || selected >= source.Count) return;
        source.Rotate(selected, direction);
        await UpdateWorkspaceAsync(selected);
    }

    private async Task RotateSheetAsync()
    {
        if (resizePreview is not { } sheet || renderedOptions is not { IsBypass: false, IsBooklet: false })
            return;
        // Change the physical paper orientation, not any source page's rotation.
        orientation.SelectedIndex = (int)(sheet.CoordinateSize.Width > sheet.CoordinateSize.Height
            ? SheetOrientation.Portrait : SheetOrientation.Landscape);
        SavePrintPreferences();
        await RebuildPreviewAsync();
    }

    private async Task DuplicateSelectedAsync()
    {
        int selected = pages.SelectedIndex;
        if (selected < 0) return;
        source.Duplicate(selected);
        removedPage = null;
        await UpdateWorkspaceAsync(selected + 1);
    }

    private async Task ExportSideAsync()
    {
        if (resizePreview is not { } sheet) return;
        var picker = new FileSavePicker { SuggestedFileName = $"NicePrint-side-{page + 1}" };
        picker.FileTypeChoices.Add("PNG image", new List<string> { ".png" });
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await FileIO.WriteBytesAsync(file, sheet.Pixels);
        status.Text = $"Saved preview sheet to {file.Name}.";
    }

    private void UpdateClassicStatus()
    {
        paperStatus.Text = $"Paper: {paper.SelectedItem}";
        zoomStatus.Text = $"Zoom: {classicViewport.ZoomFactor:P0} of fit";
        sheetStatus.Text = sheetLayout is { } layout ? $"Sheets: {layout.SheetCount}" : "Sheets: 0";
        savedStatus.Text = source.Count > 0 && sheetLayout is { } current
            ? $"Paper saved: {Math.Max(0, 1d - (double)current.SheetCount / source.Count):P0}" : "Paper saved: —";
    }
}
