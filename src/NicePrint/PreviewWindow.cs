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
    private PreviewDocument? source;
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
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1080, 820));

        printers.Header = "Output printer";
        sides.Header = "Sides";
        sides.ItemsSource = new[] { "Single-sided", "Double-sided, long edge", "Double-sided, short edge" };
        sides.SelectedIndex = 0;
        copies.Header = "Copies";
        AutomationProperties.SetName(preview, "Document page preview");

        var settings = new StackPanel { Spacing = 14, Padding = new Thickness(22) };
        settings.Children.Add(new TextBlock { Text = "Print settings", FontSize = 20 });
        settings.Children.Add(printers);
        settings.Children.Add(refresh);
        settings.Children.Add(copies);
        settings.Children.Add(sides);
        settings.Children.Add(print);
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
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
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
        printers.SelectionChanged += (_, _) => UpdateControls();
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
        source = null;
        preview.Source = null;
        counter.Text = "";
        title.Text = string.IsNullOrWhiteSpace(name) ? "Print job" : name;
        status.Text = "Rendering the first page…";
        var document = await PreviewDocument.OpenAsync(file);
        var bitmap = await RenderPreviewAsync(document, 0);
        source = document;
        SetPage(bitmap, 0);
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

        status.Text = available.Length == 0
            ? "Install an output printer in Windows, then refresh the list."
            : "Choose an output printer and review the job before sending it.";
    }

    private async Task ShowPageAsync(int index)
    {
        if (source is not null && index >= 0 && index < source.Count)
            SetPage(await RenderPreviewAsync(source, index), index);
    }

    private static async Task<BitmapImage> RenderPreviewAsync(PreviewDocument document, int index)
    {
        using var stream = await document.RenderAsync(index, 1600);
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    private void SetPage(BitmapImage bitmap, int index)
    {
        preview.Source = bitmap;
        page = index;
        counter.Text = $"Page {page + 1} of {source!.Count}";
    }

    private async Task PrintAsync()
    {
        if (source is null || printers.SelectedItem is not string queue)
            return;

        double value = copies.Value;
        if (!double.IsFinite(value) || value < 1 || value > 99 || value != Math.Truncate(value))
        {
            status.Text = "Enter a whole number of copies from 1 to 99.";
            return;
        }

        Duplex duplex = sides.SelectedIndex switch
        {
            1 => Duplex.Vertical,
            2 => Duplex.Horizontal,
            _ => Duplex.Simplex
        };

        status.Text = $"Sending to {queue}…";
        await PhysicalPrinter.SubmitAsync(source, queue, title.Text, (short)value, duplex);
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
        refresh.IsEnabled = !busy;
        printers.IsEnabled = !busy;
        copies.IsEnabled = !busy;
        sides.IsEnabled = !busy;
        print.IsEnabled = !busy && !allowClose && source is not null && printers.SelectedItem is string;
        previous.IsEnabled = !busy && source is not null && page > 0;
        next.IsEnabled = !busy && source is not null && page < source.Count - 1;
    }
}
