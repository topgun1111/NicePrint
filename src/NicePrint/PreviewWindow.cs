using System.Drawing.Printing;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using NicePrint.Core;
using Microsoft.UI.Dispatching;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace NicePrint;

internal sealed partial class PreviewWindow : Window
{
    private readonly string inboxRoot = ApplicationData.Current.TemporaryFolder.Path;
    private readonly string workspaceFolder = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "NicePrint-workspace-" + Guid.NewGuid().ToString("N"));
    private DispatcherQueueTimer? inboxTimer;
    private string jobTitle = "Print preview";
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock counter = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Image preview = new() { Stretch = Stretch.Uniform, MaxWidth = 920, MaxHeight = 980 };
    private readonly ComboBox printers = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox sides = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly NumberBox copies = new() { Minimum = 1, Maximum = 99, Value = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    private readonly Button open = new() { Content = "Add files" };
    private readonly Button refresh = new() { Content = "Refresh printers" };
    private readonly Button print = new() { Content = "Send to printer" };
    private readonly Button previous = new() { Content = "Previous" };
    private readonly Button next = new() { Content = "Next" };
    private readonly ComboBox paper = CreateChoice("Paper size");
    private readonly ComboBox tray = CreateChoice("Paper source");
    private readonly ComboBox layoutMode = CreateChoice("Layout", "Bypass", "1 up", "2 up (automatic)",
        "2 up — side by side (2×1)", "2 up — stacked (1×2)", "4 up", "8 up", "Booklet", "Custom",
        "2+1 — two front, one back", "1+2 — one front, two back");
    private readonly ComboBox orientation = CreateChoice("Orientation", "Automatic", "Portrait", "Landscape");
    private readonly CheckBox borders = new() { Content = "Page borders" };
    private readonly CheckBox enlarge = new() { Content = "Enlarge to fit", IsChecked = true };
    private readonly CheckBox grayscale = new() { Content = "Grayscale" };
    private readonly CheckBox lighten = new() { Content = "Lighten" };
    private readonly CheckBox pageTags = new() { Content = "Page tags" };
    private readonly TextBlock layoutSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox frontColumns = GridDimension("Columns", 2);
    private readonly ComboBox frontRows = GridDimension("Rows", 1);
    private readonly ComboBox backColumns = GridDimension("Columns", 1);
    private readonly ComboBox backRows = GridDimension("Rows", 1);
    private readonly StackPanel frontGrid = new() { Spacing = 3 };
    private readonly StackPanel backGrid = new() { Spacing = 3 };
    private readonly PageWorkspace<PreviewDocument> source = new();
    private readonly ListView pages = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly Button moveUp = new() { Content = "Move up" };
    private readonly Button moveDown = new() { Content = "Move down" };
    private readonly Button remove = new() { Content = "Remove" };
    private readonly Button undo = new() { Content = "Undo removal" };
    private readonly TextBox note = new() { Header = "Page note", MaxLength = 120, TextWrapping = TextWrapping.Wrap };
    private readonly Button applyNote = new() { Content = "Apply note" };
    private readonly SemaphoreSlim thumbnailWorker = new(1);
    private (int Index, WorkspacePage<PreviewDocument> Page)? removedPage;
    private SheetLayout? sheetLayout;
    private LayoutOptions? renderedOptions;
    private bool previewReady;
    private bool busy;
    private bool closing;
    private int page;
    private readonly SideWheelNavigator wheel = new();
    // Keep decoded HD sheet previews and their backing bitmaps bounded.
    private const int RecentPreviewLimit = 3;
    private readonly List<(int Side, SheetPreview Sheet, BitmapImage Image)> recentPreviews = [];
    private readonly Dictionary<bool, PaperArea> previewPaperAreas = [];
    private bool wheelNavigating;
    private int wheelTarget;

    public PreviewWindow()
    {
        Title = "NicePrint";
        try
        {
            AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "NicePrint.ico"));
        }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Window icon: {0}", error.Message); }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1320, 850));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.Maximize();

        printers.Header = "Output printer";
        sides.Header = "Sides";
        sides.ItemsSource = new[] { "Single-sided", "Double-sided, long edge", "Double-sided, short edge" };
        sides.SelectedIndex = 0;
        copies.Header = "Copies";
        layoutMode.SelectedIndex = (int)LayoutMode.One;
        orientation.SelectedIndex = (int)SheetOrientation.Auto;
        RestorePrintPreferences();
        SetPaperOptions([PhysicalPrinter.A4, PhysicalPrinter.Letter], hasPrinter: false);
        SetTrayOptions([], null);
        AutomationProperties.SetName(preview, "Document page preview");

        Content = CreateClassicWorkspace();

        AppWindow.Closing += (_, args) => args.Cancel = busy;
        Closed += (_, _) =>
        {
            closing = true;
            inboxTimer?.Stop();
            try { if (Directory.Exists(workspaceFolder)) Directory.Delete(workspaceFolder, true); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Workspace cleanup: {0}", error.Message); }
        };

        open.Click += async (_, _) => await RunAsync(OpenFileAsync);
        refresh.Click += async (_, _) => await RunAsync(RefreshPrintersAsync);
        previous.Click += async (_, _) => await RunAsync(() => ShowPageAsync(page - 1));
        next.Click += async (_, _) => await RunAsync(() => ShowPageAsync(page + 1));
        print.Click += async (_, _) => await RunAsync(PrintAsync);
        printers.SelectionChanged += async (_, _) =>
        {
            if (!busy)
            {
                if (printers.SelectedItem is string selectedPrinter)
                    SavePreference("Printer", selectedPrinter);
                await RunAsync(UpdatePrinterAsync);
            }
        };
        paper.SelectionChanged += async (_, _) => await RebuildIfIdleAsync();
        tray.SelectionChanged += async (_, _) =>
        {
            if (busy || printers.SelectedItem is not string queue) return;
            // Remember per printer, rather than applying a tray from a different driver.
            var choice = tray.SelectedItem as TrayChoice;
            SavePreference(TrayPreferenceKey(queue), choice is null ? "" : TrayIdentity(choice));
            await RebuildIfIdleAsync();
        };
        foreach (var choice in new[] { layoutMode, orientation, sides, frontColumns, frontRows, backColumns, backRows })
            choice.SelectionChanged += async (_, _) =>
            {
                if (busy) return;
                await RunAsync(async () =>
                {
                    EnsurePresetDuplex();
                    SavePrintPreferences();
                    await RebuildPreviewAsync();
                });
            };
        foreach (var check in new[] { borders, enlarge, grayscale, lighten, pageTags })
        {
            check.Checked += async (_, _) => await RebuildIfIdleAsync();
            check.Unchecked += async (_, _) => await RebuildIfIdleAsync();
        }
        pages.SelectionChanged += async (_, _) =>
        {
            if (busy)
                return;
            SyncNote();
            UpdateControls();
            if (pages.SelectedIndex >= 0 && sheetLayout is { } layout &&
                layout.SideForPage(pages.SelectedIndex) != page)
                await RunAsync(() => ShowPageAsync(layout.SideForPage(pages.SelectedIndex)));
        };
        moveUp.Click += async (_, _) => await RunAsync(() => MovePageAsync(-1));
        moveDown.Click += async (_, _) => await RunAsync(() => MovePageAsync(1));
        remove.Click += async (_, _) => await RunAsync(RemovePageAsync);
        undo.Click += async (_, _) => await RunAsync(RestorePageAsync);
        applyNote.Click += async (_, _) => await RunAsync(ApplyNoteAsync);
        UpdateControls();
        status.Text = "Add PDFs or images, or select NicePrint from a Windows Print dialog.";
    }

    public void StartWorkspace()
    {
        inboxTimer = DispatcherQueue.CreateTimer();
        inboxTimer.Interval = TimeSpan.FromMilliseconds(500);
        inboxTimer.Tick += async (_, _) => await ReceivePendingAsync();
        inboxTimer.Start();
        _ = RunAsync(RefreshPrintersAsync);
    }

    private async Task ReceivePendingAsync()
    {
        if (busy || closing || resizeDrag is not null) return;
        if (((FrameworkElement)Content).XamlRoot is not null && pendingSnapshots.TryDequeue(out var snapshot))
        {
            await RunAsync(() => OpenPrintSnapshotAsync(snapshot));
            return;
        }
        string[] pending;
        try { pending = CaptureInbox.Pending(inboxRoot); }
        catch (Exception error)
        {
            status.Text = $"Could not read incoming jobs: {error.Message}";
            return;
        }
        if (pending.Length == 0) return;

        // All changes to the workspace are serialized by RunAsync. A job arriving
        // during printing or another operation stays on disk until the next tick.
        await RunAsync(async () =>
        {
            int firstAdded = source.Count;
            int selectedBefore = pages.SelectedIndex;
            string noteDraft = note.Text;
            int failed = 0;
            foreach (string path in pending)
            {
                try
                {
                    var captured = CaptureInbox.Claim(path, workspaceFolder);
                    var file = await StorageFile.GetFileFromPathAsync(captured.PdfPath);
                    var document = await PreviewDocument.OpenAsync(file);
                    source.Add(document, string.IsNullOrWhiteSpace(captured.Title) ? "Print job" : captured.Title, document.Count);
                }
                catch (Exception error)
                {
                    failed++;
                    System.Diagnostics.Trace.TraceError("Incoming job: {0}", error);
                }
            }
            if (source.Count > firstAdded)
            {
                await UpdateWorkspaceAsync(selectedBefore >= 0 ? selectedBefore : firstAdded);
                if (selectedBefore >= 0) note.Text = noteDraft;
            }
            if (failed > 0)
                status.Text = $"{failed} incoming job(s) could not be opened. Other documents remain available.";
        });
    }

    private async Task OpenFileAsync()
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        foreach (string extension in new[] { ".pdf", ".png", ".jpg", ".jpeg", ".bmp" })
            picker.FileTypeFilter.Add(extension);

        var files = await picker.PickMultipleFilesAsync();
        if (files.Count == 0)
            return;
        int firstAdded = source.Count;
        int failed = 0;
        foreach (var file in files)
        {
            try { await ImportFileAsync(file); }
            catch (Exception error)
            {
                failed++;
                System.Diagnostics.Trace.TraceWarning("Import {0}: {1}", file.Name, error.Message);
            }
        }
        if (source.Count > firstAdded)
            await UpdateWorkspaceAsync(firstAdded);
        if (failed > 0)
            status.Text = $"Imported {files.Count - failed} file(s); {failed} could not be opened. Existing pages are retained.";
    }

    private async Task ImportFileAsync(StorageFile file)
    {
        // Keep a private copy: a moved, deleted or overwritten original must not
        // break a workspace that is still open for repeat printing.
        Directory.CreateDirectory(workspaceFolder);
        var folder = await StorageFolder.GetFolderFromPathAsync(workspaceFolder);
        StorageFile copy = await file.CopyAsync(folder, Guid.NewGuid().ToString("N") + file.FileType);
        try
        {
            var document = await PreviewDocument.OpenAsync(copy);
            source.Add(document, file.Name, document.Count);
        }
        catch
        {
            try { await copy.DeleteAsync(StorageDeleteOption.PermanentDelete); }
            catch (Exception cleanup) { System.Diagnostics.Trace.TraceWarning(cleanup.Message); }
            throw;
        }
    }

    private async Task UpdateWorkspaceAsync(int selected)
    {
        InvalidatePreview();
        bool firstLoad = sheetLayout is null && printers.ItemsSource is null;
        RebindPages(selected);
        if (firstLoad)
            await RefreshPrintersAsync();
        else
            await RebuildPreviewAsync(pages.SelectedIndex);
    }

    private void RebindPages(int selected)
    {
        var entries = Enumerable.Range(0, source.Count).Select(index => source[index]).ToArray();
        int jobs = entries.Select(entry => entry.Source).Distinct().Count();
        pages.ItemsSource = entries;
        pages.SelectedIndex = source.Count == 0 ? -1 : Math.Clamp(selected, 0, source.Count - 1);
        if (pages.SelectedItem is { } item)
            pages.ScrollIntoView(item);
        jobTitle = jobs switch { 0 => "Print preview", 1 => entries[0].JobName, _ => "Combined print job" };
        jobTable.Text = jobs == 0 ? "No documents" : string.Join("\n", entries.GroupBy(entry => entry.Source)
            .Take(6).Select(group => $"{group.First().JobName}  ·  {group.Count()}"));
        if (jobs > 6) jobTable.Text += "\n…";
        Title = jobs == 0 ? "NicePrint" : $"NicePrint — {jobTitle}";
        SyncNote();
    }

    private async Task MovePageAsync(int direction)
    {
        int from = pages.SelectedIndex;
        int to = from + direction;
        if (from < 0 || to < 0 || to >= source.Count)
            return;
        removedPage = null;
        source.Move(from, to);
        await UpdateWorkspaceAsync(to);
    }

    private Task RemovePageAsync() => RemovePageAsync(pages.SelectedIndex);

    private async Task RemovePageAsync(int index)
    {
        if (index < 0)
            return;
        removedPage = (index, source.Remove(index));
        await UpdateWorkspaceAsync(index);
    }

    private async Task RestorePageAsync()
    {
        if (removedPage is not { } removed)
            return;
        source.Restore(removed.Index, removed.Page);
        removedPage = null;
        await UpdateWorkspaceAsync(removed.Index);
    }

    private async Task ApplyNoteAsync()
    {
        int index = pages.SelectedIndex;
        if (index < 0)
            return;
        source.SetNote(index, note.Text.Trim());
        if (sheetLayout is { } layout)
            await RedrawEditedSideAsync(layout.SideForPage(index));
    }

    private void SyncNote() =>
        note.Text = pages.SelectedIndex < 0 ? "" : source[pages.SelectedIndex].Note;

    private UIElement CreatePagePanel()
    {
        var panel = new Grid { Padding = new Thickness(3), RowSpacing = 2 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(new TextBlock { Text = "Job pages", FontSize = 12 });
        pages.ItemTemplate = (DataTemplate)Application.Current.Resources["JobPageTemplate"];
        pages.ContainerContentChanging += OnPageContainerChanging;
        Grid.SetRow(pages, 1);
        panel.Children.Add(pages);

        var moves = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        moves.Children.Add(moveUp);
        moves.Children.Add(moveDown);
        var edits = new StackPanel { Spacing = 2 };
        edits.Children.Add(moves);
        var deletion = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        deletion.Children.Add(remove);
        deletion.Children.Add(undo);
        edits.Children.Add(deletion);
        Grid.SetRow(edits, 2);
        panel.Children.Add(edits);
        return panel;
    }

    private void OnPageContainerChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not WorkspacePage<PreviewDocument> entry)
            return;
        if (args.ItemContainer.ContentTemplateRoot is not Grid row)
        {
            if (args.Phase == 0)
                args.RegisterUpdateCallback(OnPageContainerChanging);
            return;
        }

        var image = (Image)row.Children[0];
        var labels = (StackPanel)row.Children[1];
        ((TextBlock)labels.Children[0]).Text = entry.JobName;
        var subtitle = (TextBlock)labels.Children[1];
        subtitle.Text = $"Page {args.ItemIndex + 1} · source {entry.SourceIndex + 1}";
        image.Source = null;
        _ = LoadThumbnailAsync(entry, args.ItemContainer, image);
    }

    private async Task LoadThumbnailAsync(WorkspacePage<PreviewDocument> entry, SelectorItem container, Image image)
    {
        await thumbnailWorker.WaitAsync();
        try
        {
            if (closing || !ReferenceEquals(container.Content, entry))
                return;
            byte[] bytes = await Task.Run(() => PageThumbnail.Render(entry));
            if (!closing && ReferenceEquals(container.Content, entry))
            {
                var bitmap = await CreateBitmapAsync(bytes);
                if (!closing && ReferenceEquals(container.Content, entry))
                    image.Source = bitmap;
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("NicePrint thumbnail unavailable (0x{0:X8}).", error.HResult);
        }
        finally { thumbnailWorker.Release(); }
    }

    private async Task RefreshPrintersAsync()
    {
        var priorPrinter = printers.SelectedItem as string ?? ReadPreference("Printer") as string;
        var available = await Task.Run(() => PrinterSettings.InstalledPrinters.Cast<string>()
            .Where(name => !PrintGeometry.IsNicePrintQueue(name))
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray());
        printers.ItemsSource = available;
        string? match = available.FirstOrDefault(name => string.Equals(name, priorPrinter, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
            printers.SelectedItem = match;
        else if (priorPrinter is null)
        {
            string? defaultPrinter = await Task.Run(() => new PrinterSettings().PrinterName);
            printers.SelectedItem = available.FirstOrDefault(name => string.Equals(name, defaultPrinter, StringComparison.OrdinalIgnoreCase));
        }
        else
            printers.SelectedIndex = -1;

        await UpdatePrinterAsync();
        if (available.Length == 0)
            status.Text = "Install an output printer in Windows, then refresh the list.";
        else if (priorPrinter is not null && match is null)
            status.Text = $"Saved printer unavailable: {priorPrinter}. Select an output printer.";
    }

    private async Task UpdatePrinterAsync()
    {
        InvalidatePreview();
        sheetLayout = null;
        var queue = printers.SelectedItem as string;
        SetTrayOptions([], null);
        var options = await Task.Run(() => PhysicalPrinter.GetPaperOptions(queue));
        SetPaperOptions(options, queue is not null);
        string? trayWarning = null;
        try
        {
            var sources = await Task.Run(() => PhysicalPrinter.GetTrayOptions(queue));
            if (!SetTrayOptions(sources, queue))
                trayWarning = "The saved paper source is unavailable. Using printer default; choose another source if needed.";
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Paper source enumeration: {0}", error.Message);
            trayWarning = "Could not read paper sources from this driver. Using printer default.";
        }
        await RebuildPreviewAsync();
        if (trayWarning is not null) status.Text = trayWarning;
    }

    private void SetPaperOptions(PaperChoice[] options, bool hasPrinter)
    {
        var prior = paper.SelectedItem as PaperChoice;
        string defaultLabel = hasPrinter ? "Printer default" : "Printer default (A4 preview)";
        var choices = new object[] { defaultLabel }.Concat(options).ToArray();
        paper.ItemsSource = choices;
        paper.SelectedItem = prior is not null
            ? options.FirstOrDefault(option => option.RawKind == prior.RawKind &&
                option.Width == prior.Width && option.Height == prior.Height)
            : null;
        if (paper.SelectedIndex < 0)
            paper.SelectedIndex = 0;
    }

    private static string TrayPreferenceKey(string queue) =>
        "Tray." + PrintGeometry.SessionFile(queue.ToUpperInvariant(), "");

    private static string TrayIdentity(TrayChoice choice) => $"{choice.RawKind}:{choice.Name}";

    private bool SetTrayOptions(TrayChoice[] options, string? queue)
    {
        tray.ItemsSource = new object[] { "Printer default" }.Concat(options).ToArray();
        var saved = queue is null ? null : ReadPreference(TrayPreferenceKey(queue)) as string;
        tray.SelectedItem = string.IsNullOrEmpty(saved) ? null : options.FirstOrDefault(option =>
            string.Equals(TrayIdentity(option), saved, StringComparison.OrdinalIgnoreCase));
        bool restored = string.IsNullOrEmpty(saved) || tray.SelectedItem is TrayChoice;
        if (tray.SelectedIndex < 0) tray.SelectedIndex = 0;
        return restored;
    }

    private static bool IsAsymmetricPreset(LayoutMode mode) => mode is LayoutMode.TwoPlusOne or LayoutMode.OnePlusTwo;

    private void EnsurePresetDuplex()
    {
        if (IsAsymmetricPreset((LayoutMode)layoutMode.SelectedIndex) && sides.SelectedIndex == 0)
            sides.SelectedIndex = 1;
    }

    private static object? ReadPreference(string key)
    {
        try { return ApplicationData.Current.LocalSettings.Values.TryGetValue("NicePrint." + key, out var value) ? value : null; }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); return null; }
    }

    private static void SavePreference(string key, object value)
    {
        try { ApplicationData.Current.LocalSettings.Values["NicePrint." + key] = value; }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
    }

    private void RestorePrintPreferences()
    {
        if (ReadPreference("Layout") is string mode && Enum.TryParse<LayoutMode>(mode, out var parsed) && Enum.IsDefined(parsed))
            layoutMode.SelectedIndex = (int)parsed;
        void RestoreIndex(ComboBox control, string key)
        {
            if (ReadPreference(key) is int index && index >= 0 && index < control.Items.Count)
                control.SelectedIndex = index;
        }
        RestoreIndex(sides, "Sides");
        RestoreIndex(orientation, "Orientation");
        RestoreIndex(frontColumns, "FrontColumns");
        RestoreIndex(frontRows, "FrontRows");
        RestoreIndex(backColumns, "BackColumns");
        RestoreIndex(backRows, "BackRows");
        EnsurePresetDuplex();
    }

    private void SavePrintPreferences()
    {
        SavePreference("Layout", ((LayoutMode)layoutMode.SelectedIndex).ToString());
        SavePreference("Sides", sides.SelectedIndex);
        SavePreference("Orientation", orientation.SelectedIndex);
        SavePreference("FrontColumns", frontColumns.SelectedIndex);
        SavePreference("FrontRows", frontRows.SelectedIndex);
        SavePreference("BackColumns", backColumns.SelectedIndex);
        SavePreference("BackRows", backRows.SelectedIndex);
    }

    private Task RebuildIfIdleAsync() => busy ? Task.CompletedTask : RunAsync(() => RebuildPreviewAsync());

    private async Task RebuildPreviewAsync(int selectedPage = -1)
    {
        recentPreviews.Clear();
        previewPaperAreas.Clear();
        InvalidatePreview();
        if (source.Count == 0)
        {
            sheetLayout = null;
            status.Text = "Add a PDF or image to start.";
            return;
        }

        sheetLayout = null;
        var mode = (LayoutMode)layoutMode.SelectedIndex;
        var options = new LayoutOptions(mode, (SheetOrientation)orientation.SelectedIndex,
            mode == LayoutMode.Booklet || IsAsymmetricPreset(mode) || sides.SelectedIndex > 0,
            0, 0,
            borders.IsChecked == true, enlarge.IsChecked == true,
            grayscale.IsChecked == true, lighten.IsChecked == true, pageTags.IsChecked == true,
            mode == LayoutMode.Custom ? new PageGrid(frontColumns.SelectedIndex + 1, frontRows.SelectedIndex + 1) : null,
            mode == LayoutMode.Custom ? new PageGrid(backColumns.SelectedIndex + 1, backRows.SelectedIndex + 1) : null);
        wheel.Reset();
        var nextLayout = new SheetLayout(source.Count, options);
        renderedOptions = options;
        sheetLayout = nextLayout;
        int side = selectedPage >= 0 ? nextLayout.SideForPage(selectedPage) : Math.Clamp(page, 0, nextLayout.SideCount - 1);
        await ShowPageAsync(side);
        status.Text = mode == LayoutMode.Booklet
            ? "Booklet uses landscape and double-sided printing on the short edge."
            : "Review the sheet before sending the job.";
    }

    private async Task ShowPageAsync(int index)
    {
        if (sheetLayout is not { } layout || renderedOptions is not { } options ||
            index < 0 || index >= layout.SideCount)
            return;

        SheetPreview rendered;
        BitmapImage bitmap;
        int cachedIndex = recentPreviews.FindIndex(entry => entry.Side == index);
        if (cachedIndex >= 0)
        {
            (_, rendered, bitmap) = recentPreviews[cachedIndex];
            recentPreviews.RemoveAt(cachedIndex);
        }
        else
        {
            string? queue = printers.SelectedItem as string;
            var choice = paper.SelectedItem as PaperChoice;
            var selectedTray = tray.SelectedItem as TrayChoice;
            PaperArea Measure(bool landscape)
            {
                if (!previewPaperAreas.TryGetValue(landscape, out var area))
                    previewPaperAreas[landscape] = area = PhysicalPrinter.Measure(queue, choice, landscape, selectedTray);
                return area;
            }

            rendered = await Task.Run(() => SheetRenderer.Preview(source, layout, options, index, Measure));
            if (wheelNavigating && index != wheelTarget)
                return;

            bitmap = await CreateBitmapAsync(rendered.BitmapBytes);
        }

        recentPreviews.Add((index, rendered, bitmap));
        if (recentPreviews.Count > RecentPreviewLimit)
            recentPreviews.RemoveAt(0);
        if (wheelNavigating && index != wheelTarget)
            return;

        page = index;
        int[] sidePages = layout.PageIndexes(index);
        if (!sidePages.Contains(pages.SelectedIndex) || pages.SelectedIndex < 0)
        {
            pages.SelectedIndex = sidePages.FirstOrDefault(i => i >= 0, -1);
            if (pages.SelectedItem is { } item)
                pages.ScrollIntoView(item);
            SyncNote();
        }

        resizePreview = rendered;
        preview.Source = bitmap;
        FitPreviewSurface();
        counter.Text = options.Duplex
            ? $"Side {page + 1} of {layout.SideCount} · {(page % 2 == 0 ? "Front" : "Back")}"
            : $"Side {page + 1} of {layout.SideCount}";
        layoutSummary.Text = $"{source.Count} pages · {layout.SideCount} sides · {layout.SheetCount} sheets per copy";
        previewReady = true;
    }

    private Task RedrawEditedSideAsync(int index)
    {
        recentPreviews.RemoveAll(entry => entry.Side == index);
        InvalidatePreview();
        return ShowPageAsync(index);
    }

    private async void OnPreviewWheel(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint((UIElement)sender);
        // Ctrl+wheel retains the native zoom gesture; horizontal wheels retain panning.
        if (args.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control) ||
            point.Properties.IsHorizontalMouseWheel)
            return;
        if (closing || sheetLayout is not { } layout || resizeDrag is not null)
            return;

        args.Handled = true;
        if (busy && !wheelNavigating)
            return;
        int from = wheelNavigating ? wheelTarget : page;
        int target = wheel.Advance(from, layout.SideCount, point.Properties.MouseWheelDelta);
        if (target == from)
            return;
        wheelTarget = target;
        if (wheelNavigating)
            return;

        wheelNavigating = true;
        try
        {
            // Coalesce rapid wheel input while rendering; never render concurrently.
            await RunAsync(async () =>
            {
                while (!closing && page != wheelTarget)
                    await ShowPageAsync(wheelTarget);
            });
        }
        finally
        {
            wheelNavigating = false;
            wheelTarget = page;
        }
    }

    private static async Task<BitmapImage> CreateBitmapAsync(byte[] pixels)
    {
        using var bytes = new MemoryStream(pixels, writable: false);
        using var stream = bytes.AsRandomAccessStream();
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    private static ComboBox GridDimension(string header, int defaultValue)
    {
        var choice = CreateChoice(header, "1", "2", "3", "4");
        choice.SelectedIndex = defaultValue - 1;
        return choice;
    }

    private static void ConfigureGrid(StackPanel panel, string label, ComboBox columns, ComboBox rows)
    {
        panel.Children.Add(new TextBlock { Text = label });
        var fields = new Grid { ColumnSpacing = 8 };
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(rows, 1);
        fields.Children.Add(columns);
        fields.Children.Add(rows);
        panel.Children.Add(fields);
    }

    private void InvalidatePreview()
    {
        previewReady = false;
        ClearResizePreview();
        preview.Source = null;
        counter.Text = "";
        layoutSummary.Text = "";
    }

    private static ComboBox CreateChoice(string header, params string[] values) => new()
    {
        Header = header, ItemsSource = values, HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private async Task PrintAsync()
    {
        if (!previewReady || source.Count == 0 || sheetLayout is null || renderedOptions is null ||
            printers.SelectedItem is not string queue)
            return;

        double value = copies.Value;
        if (!double.IsFinite(value) || value < 1 || value > 99 || value != Math.Truncate(value))
        {
            status.Text = "Enter a whole number of copies from 1 to 99.";
            return;
        }

        Duplex duplex = renderedOptions.IsBooklet ? Duplex.Horizontal : sides.SelectedIndex switch
        {
            1 => Duplex.Vertical,
            2 => Duplex.Horizontal,
            _ => Duplex.Simplex
        };

        if (PrintGeometry.IsMicrosoftPdfQueue(queue))
        {
            await SavePrintedPdfAsync(queue, (short)value, sheetLayout, renderedOptions);
            return;
        }

        status.Text = $"Sending to {queue}…";
        await PhysicalPrinter.SubmitAsync(source, queue, jobTitle, (short)value, duplex,
            sheetLayout, renderedOptions, paper.SelectedItem as PaperChoice, tray.SelectedItem as TrayChoice);
        status.Text = $"Sent to {queue}. Check its Windows queue for delivery status.";
        await ArchivePrintedJobAsync(sheetLayout, renderedOptions, queue, (short)value);
    }

    private async Task SavePrintedPdfAsync(string queue, short count, SheetLayout layout, LayoutOptions options)
    {
        var picker = new FileSavePicker { SuggestedFileName = "NicePrint" };
        picker.FileTypeChoices.Add("PDF document", new List<string> { ".pdf" });
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        status.Text = "Choose where to save the PDF…";
        var destination = await picker.PickSaveFileAsync();
        if (destination is null)
        {
            status.Text = "PDF save canceled. Your documents are still available.";
            return;
        }

        await CreatePrintedPdfAsync(queue, count, layout, options, destination);
        await ArchivePrintedJobAsync(layout, options, queue, count);
    }

    private async Task CreatePrintedPdfAsync(string queue, short count, SheetLayout layout, LayoutOptions options, StorageFile destination)
    {
        // Print to an unused local file first. The picker may create a placeholder
        // or select a cloud file; do not hand either path directly to the driver.
        string temporary = Path.Combine(inboxRoot, $"NicePrint-output-{Guid.NewGuid():N}.pdf");
        try
        {
            status.Text = "Creating PDF…";
            await PhysicalPrinter.SubmitAsync(source, queue, jobTitle, count, Duplex.Simplex,
                layout, options, paper.SelectedItem as PaperChoice, tray.SelectedItem as TrayChoice, temporary);

            int expectedPages = checked(layout.SideCount * count);
            // The Windows spooler may finish writing after PrintDocument.Print returns.
            // Confirm a readable PDF with the full page count before replacing the chosen file.
            StorageFile? completed = null;
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(30))
            {
                try
                {
                    if (File.Exists(temporary))
                    {
                        var candidate = await StorageFile.GetFileFromPathAsync(temporary);
                        var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(candidate);
                        if (pdf.PageCount == (uint)expectedPages)
                        {
                            completed = candidate;
                            break;
                        }
                    }
                }
                catch (Exception error)
                {
                    System.Diagnostics.Trace.TraceInformation("PDF output pending: {0}", error.Message);
                }
                await Task.Delay(250);
            }

            if (completed is null)
                throw new InvalidOperationException("Microsoft Print to PDF did not produce a readable, complete PDF. Check its Windows printer queue and try again. Your documents remain available.");

            await completed.CopyAndReplaceAsync(destination);
            status.Text = $"Saved {expectedPages} PDF page(s) to {destination.Name}.";
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("PDF output cleanup: {0}", error.Message); }
        }
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (busy || closing)
            return;
        busy = true;
        UpdateControls();
        try { await operation(); }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("NicePrint operation: {0}", error);
            status.Text = error is InvalidOperationException or InvalidPrinterException or InvalidDataException
                ? error.Message
                : $"NicePrint could not complete the operation: {error.Message} (0x{error.HResult:X8}).";
        }
        finally
        {
            busy = false;
            if (!closing)
                UpdateControls();
        }
    }

    private void UpdateControls()
    {
        open.IsEnabled = !busy;
        refresh.IsEnabled = !busy;
        printers.IsEnabled = !busy;
        copies.IsEnabled = !busy;
        var mode = (LayoutMode)layoutMode.SelectedIndex;
        bool allowLayout = !busy && mode != LayoutMode.Bypass;
        bool custom = mode == LayoutMode.Custom;
        frontGrid.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        backGrid.Visibility = custom && sides.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        frontColumns.IsEnabled = frontRows.IsEnabled = backColumns.IsEnabled = backRows.IsEnabled = !busy;
        int selected = pages.SelectedIndex;
        pages.IsEnabled = !busy;
        moveUp.IsEnabled = !busy && selected > 0;
        moveDown.IsEnabled = !busy && selected >= 0 && selected < source.Count - 1;
        remove.IsEnabled = !busy && selected >= 0;
        undo.IsEnabled = !busy && removedPage is not null;
        note.IsEnabled = applyNote.IsEnabled = !busy && selected >= 0 && mode != LayoutMode.Bypass;
        sides.IsEnabled = !busy && mode != LayoutMode.Booklet;
        paper.IsEnabled = !busy;
        tray.IsEnabled = !busy && printers.SelectedItem is string && tray.Items.Count > 1;
        layoutMode.IsEnabled = !busy;
        orientation.IsEnabled = allowLayout && mode != LayoutMode.Booklet;
        borders.IsEnabled = allowLayout;
        enlarge.IsEnabled = allowLayout;
        grayscale.IsEnabled = allowLayout;
        lighten.IsEnabled = allowLayout;
        pageTags.IsEnabled = allowLayout;
        print.IsEnabled = !busy && previewReady && printers.SelectedItem is string;
        ToolTipService.SetToolTip(print, PrintGeometry.IsMicrosoftPdfQueue(printers.SelectedItem as string)
            ? "Save all printed sides as PDF" : "Send to printer");
        previous.IsEnabled = !busy && sheetLayout is not null && page > 0;
        next.IsEnabled = !busy && sheetLayout is not null && page < sheetLayout.SideCount - 1;
        UpdateResizeControls();
        UpdateClassicControls();
    }
}
