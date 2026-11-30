using System.Drawing.Printing;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using NicePrint.Core;
using Windows.Foundation;
using Windows.Graphics.Printing.Workflow;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace NicePrint;

internal sealed class PreviewWindow : Window
{
    private readonly PrintWorkflowJobUISession? session;
    private readonly TextBlock title = new() { Text = "Print preview", FontSize = 26, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock counter = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Image preview = new() { Stretch = Stretch.Uniform, MaxWidth = 920, MaxHeight = 980 };
    private readonly ComboBox printers = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox sides = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly NumberBox copies = new() { Minimum = 1, Maximum = 99, Value = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
    private readonly Button open = new() { Content = "Open file" };
    private readonly Button refresh = new() { Content = "Refresh printers" };
    private readonly Button print = new() { Content = "Send to printer" };
    private readonly Button previous = new() { Content = "Previous" };
    private readonly Button next = new() { Content = "Next" };
    private readonly ComboBox paper = CreateChoice("Paper size");
    private readonly ComboBox layoutMode = CreateChoice("Layout", "Bypass", "1 up", "2 up", "4 up", "8 up", "Booklet");
    private readonly ComboBox orientation = CreateChoice("Orientation", "Automatic", "Portrait", "Landscape");
    private readonly NumberBox gutter = CreateMargin("Gutter (mm)");
    private readonly NumberBox binding = CreateMargin("Binding margin (mm)");
    private readonly CheckBox borders = new() { Content = "Page borders" };
    private readonly CheckBox enlarge = new() { Content = "Enlarge to fit", IsChecked = true };
    private readonly CheckBox grayscale = new() { Content = "Grayscale" };
    private readonly CheckBox lighten = new() { Content = "Lighten" };
    private readonly CheckBox pageTags = new() { Content = "Page tags" };
    private readonly TextBlock layoutSummary = new() { TextWrapping = TextWrapping.Wrap };
    private PreviewDocument? source;
    private SheetLayout? sheetLayout;
    private LayoutOptions? renderedOptions;
    private bool previewReady;
    private string? sessionId;
    private Deferral? sessionDeferral;
    private bool busy;
    private bool closing;
    private bool allowClose;
    private int page;

    public PreviewWindow(PrintWorkflowJobUISession? session)
    {
        this.session = session;
        Title = "NicePrint";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1180, 850));

        printers.Header = "Output printer";
        sides.Header = "Sides";
        sides.ItemsSource = new[] { "Single-sided", "Double-sided, long edge", "Double-sided, short edge" };
        sides.SelectedIndex = 0;
        copies.Header = "Copies";
        layoutMode.SelectedIndex = (int)LayoutMode.One;
        orientation.SelectedIndex = (int)SheetOrientation.Auto;
        SetPaperOptions([PhysicalPrinter.A4, PhysicalPrinter.Letter], hasPrinter: false);
        AutomationProperties.SetName(preview, "Document page preview");

        var settings = new StackPanel { Spacing = 14, Padding = new Thickness(22) };
        settings.Children.Add(new TextBlock { Text = "Print settings", FontSize = 20 });
        settings.Children.Add(printers);
        settings.Children.Add(refresh);
        settings.Children.Add(copies);
        settings.Children.Add(sides);
        settings.Children.Add(new TextBlock { Text = "Page layout", FontSize = 20, Margin = new Thickness(0, 8, 0, 0) });
        settings.Children.Add(paper);
        settings.Children.Add(layoutMode);
        settings.Children.Add(orientation);
        settings.Children.Add(gutter);
        settings.Children.Add(binding);
        settings.Children.Add(borders);
        settings.Children.Add(enlarge);
        settings.Children.Add(new TextBlock { Text = "Ink and marks", FontSize = 20, Margin = new Thickness(0, 8, 0, 0) });
        settings.Children.Add(grayscale);
        settings.Children.Add(lighten);
        settings.Children.Add(pageTags);
        settings.Children.Add(layoutSummary);
        settings.Children.Add(status);

        var sidebar = new ScrollViewer { Content = settings, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        navigation.Children.Add(previous);
        navigation.Children.Add(counter);
        navigation.Children.Add(next);
        var prep = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        if (session is null)
            prep.Children.Add(open);
        prep.Children.Add(navigation);
        prep.Children.Add(print);

        var workspace = new Grid { Padding = new Thickness(24), RowSpacing = 16 };
        workspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        workspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        workspace.RowDefinitions.Add(new RowDefinition());
        var viewport = new ScrollViewer
        {
            Content = preview,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            ZoomMode = ZoomMode.Enabled,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        workspace.Children.Add(title);
        Grid.SetRow(prep, 1);
        workspace.Children.Add(prep);
        Grid.SetRow(viewport, 2);
        workspace.Children.Add(viewport);

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        layout.Children.Add(workspace);
        Grid.SetColumn(sidebar, 1);
        layout.Children.Add(sidebar);
        Content = layout;

        AppWindow.Closing += (_, args) => args.Cancel = busy && !allowClose;
        Closed += (_, _) =>
        {
            closing = true;
            if (session is not null)
                session.VirtualPrinterUIDataAvailable -= OnJob;
            sessionDeferral?.Complete();
            sessionDeferral = null;
        };

        open.Click += async (_, _) => await RunAsync(OpenFileAsync);
        refresh.Click += async (_, _) => await RunAsync(RefreshPrintersAsync);
        previous.Click += async (_, _) => await RunAsync(() => ShowPageAsync(page - 1));
        next.Click += async (_, _) => await RunAsync(() => ShowPageAsync(page + 1));
        print.Click += async (_, _) => await RunAsync(PrintAsync);
        printers.SelectionChanged += async (_, _) =>
        {
            if (!busy)
                await RunAsync(UpdatePrinterAsync);
        };
        foreach (var choice in new[] { paper, layoutMode, orientation, sides })
            choice.SelectionChanged += async (_, _) => await RebuildIfIdleAsync();
        foreach (var margin in new[] { gutter, binding })
            margin.ValueChanged += async (_, _) => await RebuildIfIdleAsync();
        foreach (var check in new[] { borders, enlarge, grayscale, lighten, pageTags })
        {
            check.Checked += async (_, _) => await RebuildIfIdleAsync();
            check.Unchecked += async (_, _) => await RebuildIfIdleAsync();
        }
        UpdateControls();
        if (session is null)
            status.Text = "Open a PDF or image, or select NicePrint from a Windows Print dialog.";
    }

    public void StartCapture()
    {
        if (session is null)
            return;

        status.Text = "Waiting for the Windows print job…";
        session.VirtualPrinterUIDataAvailable += OnJob;
        try { session.Start(); }
        catch (Exception error)
        {
            status.Text = $"Windows could not start the print preview (0x{error.HResult:X8}).";
        }
    }

    private void OnJob(PrintWorkflowJobUISession sender, PrintWorkflowVirtualPrinterUIEventArgs args)
    {
        var deferral = args.GetDeferral();
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            if (closing || sessionDeferral is not null)
            {
                deferral.Complete();
                return;
            }

            sessionDeferral = deferral;
            await RunAsync(async () =>
            {
                sessionId = args.Configuration.SessionId;
                var file = await ApplicationData.Current.TemporaryFolder.GetFileAsync(
                    PrintGeometry.SessionFile(sessionId, ".pdf"));
                await LoadAsync(file, args.Configuration.JobTitle);
            });
        }))
            deferral.Complete();
    }

    private async Task OpenFileAsync()
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        foreach (string extension in new[] { ".pdf", ".png", ".jpg", ".jpeg", ".bmp" })
            picker.FileTypeFilter.Add(extension);

        var file = await picker.PickSingleFileAsync();
        if (file is not null)
            await LoadAsync(file, file.Name);
    }

    private async Task LoadAsync(StorageFile file, string name)
    {
        status.Text = "Rendering the first sheet…";
        var document = await PreviewDocument.OpenAsync(file);
        InvalidatePreview();
        sheetLayout = null;
        source = document;
        title.Text = string.IsNullOrWhiteSpace(name) ? "Print job" : name;
        page = 0;
        await RefreshPrintersAsync();
    }

    private async Task RefreshPrintersAsync()
    {
        var priorPrinter = printers.SelectedItem as string;
        var available = await Task.Run(() => PrinterSettings.InstalledPrinters.Cast<string>()
            .Where(name => !PrintGeometry.IsNicePrintQueue(name))
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray());
        printers.ItemsSource = available;
        if (priorPrinter is not null && available.Contains(priorPrinter))
            printers.SelectedItem = priorPrinter;

        await UpdatePrinterAsync();
        if (available.Length == 0)
            status.Text = "Install an output printer in Windows, then refresh the list.";
    }

    private async Task UpdatePrinterAsync()
    {
        InvalidatePreview();
        sheetLayout = null;
        var queue = printers.SelectedItem as string;
        var options = await Task.Run(() => PhysicalPrinter.GetPaperOptions(queue));
        SetPaperOptions(options, queue is not null);
        await RebuildPreviewAsync();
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

    private Task RebuildIfIdleAsync() => busy ? Task.CompletedTask : RunAsync(RebuildPreviewAsync);

    private async Task RebuildPreviewAsync()
    {
        InvalidatePreview();
        if (source is null)
            return;

        sheetLayout = null;
        var mode = (LayoutMode)layoutMode.SelectedIndex;
        bool noLayout = mode == LayoutMode.Bypass;
        var options = new LayoutOptions(mode, (SheetOrientation)orientation.SelectedIndex,
            mode == LayoutMode.Booklet || sides.SelectedIndex > 0,
            noLayout ? 0 : ReadMargin(gutter), noLayout ? 0 : ReadMargin(binding),
            borders.IsChecked == true, enlarge.IsChecked == true,
            grayscale.IsChecked == true, lighten.IsChecked == true, pageTags.IsChecked == true);
        var nextLayout = new SheetLayout(source.Count, options);
        renderedOptions = options;
        sheetLayout = nextLayout;
        await ShowPageAsync(Math.Clamp(page, 0, nextLayout.SideCount - 1));
        status.Text = mode == LayoutMode.Booklet
            ? "Booklet uses landscape and double-sided printing on the short edge."
            : "Review the sheet and select an output printer before sending the job.";
    }

    private async Task ShowPageAsync(int index)
    {
        if (source is not { } document || sheetLayout is not { } layout || renderedOptions is not { } options ||
            index < 0 || index >= layout.SideCount)
            return;

        InvalidatePreview();
        page = index;
        string? queue = printers.SelectedItem as string;
        var choice = paper.SelectedItem as PaperChoice;
        byte[] pixels = await Task.Run(() => SheetRenderer.Preview(document, layout, options, index, queue, choice));
        using var bytes = new MemoryStream(pixels, writable: false);
        using var stream = bytes.AsRandomAccessStream();
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        preview.Source = bitmap;
        counter.Text = $"Side {page + 1} of {layout.SideCount}";
        layoutSummary.Text = $"{document.Count} pages · {layout.SideCount} sides · {layout.SheetCount} sheets per copy";
        previewReady = true;
    }

    private void InvalidatePreview()
    {
        previewReady = false;
        preview.Source = null;
        counter.Text = "";
        layoutSummary.Text = "";
    }

    private static float ReadMargin(NumberBox control)
    {
        double value = control.Value;
        if (!double.IsFinite(value) || value < 0 || value > 40)
            throw new InvalidOperationException("Enter gutter and binding margins from 0 to 40 mm.");
        return SheetLayout.Millimeters((float)value);
    }

    private static ComboBox CreateChoice(string header, params string[] values) => new()
    {
        Header = header, ItemsSource = values, HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private static NumberBox CreateMargin(string header) => new()
    {
        Header = header, Value = 0, Minimum = 0, Maximum = 40,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
    };

    private async Task PrintAsync()
    {
        if (!previewReady || source is null || sheetLayout is null || renderedOptions is null ||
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

        status.Text = $"Sending to {queue}…";
        await PhysicalPrinter.SubmitAsync(source, queue, title.Text, (short)value, duplex,
            sheetLayout, renderedOptions, paper.SelectedItem as PaperChoice);
        if (sessionId is not null)
        {
            var path = Path.Combine(ApplicationData.Current.TemporaryFolder.Path,
                PrintGeometry.SessionFile(sessionId, ".submitted"));
            try { File.WriteAllBytes(path, []); }
            catch (Exception error)
            {
                status.Text = $"Sent to {queue}, but Windows could not update the NicePrint job (0x{error.HResult:X8}).";
                print.Content = "Job sent";
                allowClose = true;
                return;
            }

            allowClose = true;
            Close();
            return;
        }

        status.Text = $"Sent to {queue}. Check its Windows queue for delivery status.";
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
            status.Text = error is InvalidOperationException or InvalidPrinterException
                ? error.Message
                : $"NicePrint could not complete the operation (0x{error.HResult:X8}).";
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
        refresh.IsEnabled = !busy && (session is null || source is not null);
        printers.IsEnabled = !busy;
        copies.IsEnabled = !busy;
        var mode = (LayoutMode)layoutMode.SelectedIndex;
        bool allowLayout = !busy && mode != LayoutMode.Bypass;
        sides.IsEnabled = !busy && mode != LayoutMode.Booklet;
        paper.IsEnabled = !busy;
        layoutMode.IsEnabled = !busy;
        orientation.IsEnabled = allowLayout && mode != LayoutMode.Booklet;
        gutter.IsEnabled = allowLayout && mode is not LayoutMode.One;
        binding.IsEnabled = allowLayout;
        borders.IsEnabled = allowLayout;
        enlarge.IsEnabled = allowLayout;
        grayscale.IsEnabled = allowLayout;
        lighten.IsEnabled = allowLayout;
        pageTags.IsEnabled = allowLayout;
        print.IsEnabled = !busy && !allowClose && previewReady && printers.SelectedItem is string;
        previous.IsEnabled = !busy && sheetLayout is not null && page > 0;
        next.IsEnabled = !busy && sheetLayout is not null && page < sheetLayout.SideCount - 1;
    }
}
