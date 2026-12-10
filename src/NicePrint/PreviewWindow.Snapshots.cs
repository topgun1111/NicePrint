using System.Drawing.Printing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NicePrint.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace NicePrint;

internal sealed partial class PreviewWindow
{
    private readonly Queue<StorageFile> pendingSnapshots = new();

    internal void QueueSnapshot(StorageFile file)
    {
        if (string.Equals(file.FileType, PrintSnapshot.Extension, StringComparison.OrdinalIgnoreCase))
            pendingSnapshots.Enqueue(file);
    }

    private SnapshotSettings GetSnapshotSettings(LayoutOptions options, string? queue, short count) =>
        new(options, queue, count, sides.SelectedIndex, paper.SelectedItem as PaperChoice, tray.SelectedItem as TrayChoice);

    private async Task ArchivePrintedJobAsync(SheetLayout layout, LayoutOptions options, string queue, short count)
    {
        string result = status.Text;
        try
        {
            var settings = GetSnapshotSettings(options, queue, count);
            status.Text = result + " Saving an editable snapshot…";
            await Task.Run(() => SaveSnapshot(PrintSnapshot.Folder, layout, settings));
            status.Text = result + @" Editable snapshot saved in Documents\NicePrint.";
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Print snapshot: {0}", error);
            status.Text = result + $" Could not save an editable snapshot: {error.Message}";
        }
    }

    private string SaveSnapshot(string folder, SheetLayout layout, SnapshotSettings settings)
    {
        byte[]? thumbnail = null;
        try
        {
            thumbnail = SheetRenderer.SnapshotThumbnail(source, layout, settings.Layout,
                settings.Printer, settings.Paper, settings.Tray);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Snapshot thumbnail: {0}", error);
        }

        return PrintSnapshot.Save(folder, source, settings, thumbnail);
    }

    private static async Task OpenPrintSnapshotFolderAsync()
    {
        string folder = PrintSnapshot.Folder;
        Directory.CreateDirectory(folder);
        if (!await Windows.System.Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(folder)))
            throw new InvalidOperationException("Could not open the print snapshots folder.");
    }

    private async Task OpenPrintSnapshotAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(PrintSnapshot.Extension);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file is not null)
            await OpenPrintSnapshotAsync(file);
    }

    private async Task OpenPrintSnapshotAsync(StorageFile file)
    {
        if (source.Count > 0 || removedPage.HasValue)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = ((FrameworkElement)Content).XamlRoot,
                Title = "Open print snapshot?",
                Content = "Opening this snapshot replaces the pages and edits in the current workspace.",
                PrimaryButtonText = "Open snapshot",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        }

        var (settings, restored, hasThumbnail) = await PrintSnapshot.LoadAsync(file, workspaceFolder);
        bool fallback = await RestoreSnapshotAsync(settings, restored);
        if (!hasThumbnail && !string.IsNullOrEmpty(file.Path))
        {
            status.Text = "Creating an Explorer thumbnail for this snapshot…";
            var current = GetSnapshotSettings(settings.Layout, printers.SelectedItem as string, settings.Copies);
            try
            {
                await Task.Run(() => PrintSnapshot.AddThumbnail(file.Path,
                    () => SheetRenderer.SnapshotThumbnail(source, new SheetLayout(source.Count, settings.Layout),
                        settings.Layout, current.Printer, current.Paper, current.Tray)));
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceWarning("Could not add snapshot thumbnail: {0}", error);
            }
        }
        status.Text = fallback
            ? "Editable snapshot opened. Some saved printer settings are unavailable. Review the preview before printing."
            : "Editable snapshot opened. You can change the layout and pages before printing again.";
    }

    private async Task<bool> RestoreSnapshotAsync(SnapshotSettings settings, WorkspacePage<PreviewDocument>[] restored)
    {
        var queue = printers.Items.OfType<string>().FirstOrDefault(name =>
            string.Equals(name, settings.Printer, StringComparison.OrdinalIgnoreCase));
        // Query the driver before replacing the active workspace.
        PaperChoice[] stock;
        try { stock = await Task.Run(() => PhysicalPrinter.GetPaperOptions(queue)); }
        catch (InvalidPrinterException error)
        {
            System.Diagnostics.Trace.TraceWarning("Snapshot printer: {0}", error.Message);
            queue = null;
            stock = PhysicalPrinter.GetPaperOptions(null);
        }

        TrayChoice[] trays = [];
        bool fallback = queue is null;
        try { trays = await Task.Run(() => PhysicalPrinter.GetTrayOptions(queue)); }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Snapshot paper sources: {0}", error.Message);
            fallback = true;
        }

        printers.SelectedItem = queue;
        SetPaperOptions(stock, queue is not null);
        paper.SelectedItem = settings.Paper is { } savedPaper
            ? stock.FirstOrDefault(choice => choice.RawKind == savedPaper.RawKind &&
                choice.Width == savedPaper.Width && choice.Height == savedPaper.Height) : null;
        if (paper.SelectedIndex < 0)
        {
            fallback |= settings.Paper is not null;
            paper.SelectedIndex = 0;
        }
        SetTrayOptions(trays, queue);
        tray.SelectedItem = queue is not null && settings.Tray is { } savedTray
            ? trays.FirstOrDefault(choice => TrayIdentity(choice) == TrayIdentity(savedTray)) : null;
        if (tray.SelectedIndex < 0)
        {
            fallback |= settings.Tray is not null;
            tray.SelectedIndex = 0;
        }

        var layout = settings.Layout;
        layoutMode.SelectedIndex = (int)layout.Mode;
        orientation.SelectedIndex = (int)layout.Orientation;
        sides.SelectedIndex = settings.Sides;
        EnsurePresetDuplex();
        copies.Value = settings.Copies;
        frontColumns.SelectedIndex = layout.Front.Columns - 1;
        frontRows.SelectedIndex = layout.Front.Rows - 1;
        backColumns.SelectedIndex = layout.Back.Columns - 1;
        backRows.SelectedIndex = layout.Back.Rows - 1;
        borders.IsChecked = layout.Borders;
        enlarge.IsChecked = layout.Enlarge;
        grayscale.IsChecked = layout.Grayscale;
        lighten.IsChecked = layout.Lighten;
        pageTags.IsChecked = layout.PageTags;

        source.Replace(restored);
        removedPage = null;
        await UpdateWorkspaceAsync(0);
        return fallback;
    }
}
