using System.Drawing.Printing;
using NicePrint.Core;
using Windows.Storage;
using D = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace NicePrint;

internal sealed partial class PreviewWindow
{
    // Only invoked by the explicit packaged-app CI activation argument.
    // Never prints to a physical device.
    internal async Task RunFeatureSmokeAsync()
    {
        string local = ApplicationData.Current.LocalFolder.Path;
        string report = Path.Combine(local, "NicePrint-feature-test.log");
        string done = Path.Combine(local, "NicePrint-feature-test.done");
        string fixtures = Path.Combine(inboxRoot, "NicePrint-test-" + Guid.NewGuid().ToString("N"));
        bool passed = false;
        void Log(string text) => File.AppendAllText(report, text + Environment.NewLine);
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException(name);
            Log("PASS: " + name);
        }

        try
        {
            File.WriteAllText(report, "");
            Directory.CreateDirectory(fixtures);
            await RunAsync(async () =>
            {
                // No hardware is needed to exercise the renderer.
                printers.ItemsSource = Array.Empty<string>();
                SetPaperOptions([PhysicalPrinter.A4, PhysicalPrinter.Letter], false);
                foreach (var (name, format, width, height) in new[] {
                    ("portrait.png", Imaging.ImageFormat.Png, 300, 500),
                    ("landscape.jpg", Imaging.ImageFormat.Jpeg, 500, 300),
                    ("square.bmp", Imaging.ImageFormat.Bmp, 300, 300) })
                {
                    string path = Path.Combine(fixtures, name);
                    using (var bitmap = new D.Bitmap(width, height))
                    using (var graphics = D.Graphics.FromImage(bitmap))
                    {
                        graphics.Clear(D.Color.White);
                        graphics.FillRectangle(D.Brushes.DarkBlue, 10, 10, width / 2, height / 2);
                        bitmap.Save(path, format);
                    }
                    await ImportFileAsync(await StorageFile.GetFileFromPathAsync(path));
                    File.Delete(path);
                    Log("PASS: import " + name);
                }
                string pdfPath = Path.Combine(fixtures, "document.pdf");
                WriteFixturePdf(pdfPath);
                await ImportFileAsync(await StorageFile.GetFileFromPathAsync(pdfPath));
                Check(source.Count == 4, "PNG/JPEG/BMP/PDF append as four pages");

                string snapshotRoot = Path.Combine(fixtures, "snapshots");
                string? twoUpSnapshot = await Task.Run(() =>
                {
                    var options = new LayoutOptions(LayoutMode.TwoAcross, SheetOrientation.Landscape, false,
                        0, 0, false, true, false, false, false);
                    var layout = new SheetLayout(source.Count, options);
                    var paper = PhysicalPrinter.Measure(null, PhysicalPrinter.A4, true);
                    using var snapshots = new PrintSnapshots(snapshotRoot);
                    snapshots.Capture(0, paper, graphics =>
                        SheetRenderer.Draw(graphics, source, layout, options, 0, paper.Printable, true, 300));
                    return snapshots.Publish("Two-up fixture");
                });
                Check(twoUpSnapshot is not null, "save two-up print snapshot");
                using (var bitmap = new D.Bitmap(Directory.GetFiles(twoUpSnapshot!, "Side-*.png").Single()))
                {
                    bool ContainsBlue(int start, int end)
                    {
                        for (int x = start; x < end; x += 20)
                            for (int y = 0; y < bitmap.Height; y += 20)
                            {
                                var pixel = bitmap.GetPixel(x, y);
                                if (pixel.B > 80 && pixel.R < 50 && pixel.G < 50) return true;
                            }
                        return false;
                    }
                    Check(bitmap.Width == PhysicalPrinter.A4.Height * 3 && bitmap.Height == PhysicalPrinter.A4.Width * 3 &&
                        bitmap.GetPixel(0, 0).ToArgb() == D.Color.White.ToArgb() &&
                        ContainsBlue(0, bitmap.Width / 2) && ContainsBlue(bitmap.Width / 2, bitmap.Width),
                        "landscape PNG includes white margins and both images side by side");
                }
                string bad = Path.Combine(fixtures, "broken.png");
                File.WriteAllText(bad, "not an image");
                bool rejected = false;
                try { await ImportFileAsync(await StorageFile.GetFileFromPathAsync(bad)); }
                catch { rejected = true; }
                Check(rejected && source.Count == 4, "invalid image rejected without damaging workspace");

                sides.SelectedIndex = 0;
                orientation.SelectedIndex = (int)SheetOrientation.Auto;
                foreach (LayoutMode mode in Enum.GetValues<LayoutMode>())
                {
                    layoutMode.SelectedIndex = (int)mode;
                    sides.SelectedIndex = 0;
                    EnsurePresetDuplex();
                    await UpdateWorkspaceAsync(0);
                    if (sheetLayout is not { } layout) throw new InvalidOperationException("No sheet layout: " + mode);
                    for (int side = 0; side < layout.SideCount; side++)
                    {
                        await ShowPageAsync(side);
                        if (!previewReady || resizePreview is not { Pixels.Length: > 0 })
                            throw new InvalidOperationException("Render failed: " + mode + " side " + side);
                    }
                    Check(true, "render every side: " + mode);
                }

                layoutMode.SelectedIndex = (int)LayoutMode.Two;
                sides.SelectedIndex = 0;
                await UpdateWorkspaceAsync(0);
                Check(previewReady && pages.SelectedIndex == 0, "select first page");
                await RotatePageAsync(0, 1);
                Check(source[0].QuarterTurns == 1 && source[1].QuarterTurns == 0, "independent page rotation");
                await ApplyPlacementAsync(false, false);
                Check(source[0].Placement == PagePlacement.Full, "fill selected page");
                await ApplyPlacementAsync(false, true);
                Check(source[0].Placement is null, "reset manual placement");
                note.Text = "Smoke note";
                await ApplyNoteAsync();
                Check(source[0].Note == "Smoke note", "apply note");
                await DuplicateSelectedAsync();
                Check(source.Count == 5 && source[1].QuarterTurns == 1, "duplicate page with edits");
                await MovePageAsync(1);
                Check(source[2].Note == "Smoke note", "move retains edits");
                await RemovePageAsync();
                Check(source.Count == 4, "remove page");
                await RestorePageAsync();
                Check(source.Count == 5, "undo page removal");
                grayscale.IsChecked = true;
                lighten.IsChecked = true;
                borders.IsChecked = true;
                pageTags.IsChecked = true;
                await RebuildPreviewAsync(0);
                Check(previewReady && renderedOptions is { Grayscale: true, Lighten: true, Borders: true, PageTags: true }, "render image effects");
                await RotateSheetAsync();
                Check(previewReady && orientation.SelectedIndex != (int)SheetOrientation.Auto, "rotate paper");
                CaptureInbox.Publish(inboxRoot, pdfPath, "Incoming fixture");
                File.Delete(pdfPath);
                passed = true;
            });
            if (!passed) throw new InvalidOperationException(status.Text);

            passed = false;
            int selected = pages.SelectedIndex;
            note.Text = "Unfinished note draft";
            await ReceivePendingAsync();
            Check(source.Count == 6 && pages.SelectedIndex == selected && note.Text == "Unfinished note draft", "incoming job appends and preserves active edit");
            Check(CaptureInbox.Pending(inboxRoot).Length == 0, "inbox consumed once");
            await ReceivePendingAsync();
            Check(source.Count == 6, "no duplicate import");

            await RunAsync(async () =>
            {
                await RefreshPrintersAsync();
                var available = PrinterSettings.InstalledPrinters.Cast<string>().ToArray();
                Check(available.Any(PrintGeometry.IsNicePrintQueue) && !printers.Items.Cast<string>().Any(PrintGeometry.IsNicePrintQueue), "virtual printer registered and excluded from output");
                const string sampleQueue = @"\\server\Brother DCP-T830DW";
                var preferences = PrinterUiCommand(sampleQueue, PrinterUiAction.Preferences);
                var queueCommand = PrinterUiCommand(sampleQueue, PrinterUiAction.Queue);
                Check(preferences.ArgumentList.SequenceEqual(new[] { Path.Combine(Environment.SystemDirectory, "printui.dll") + ",PrintUIEntry", "/e", "/n", sampleQueue }) &&
                    queueCommand.ArgumentList.SequenceEqual(new[] { Path.Combine(Environment.SystemDirectory, "printui.dll") + ",PrintUIEntry", "/o", "/n", sampleQueue }),
                    "printer shortcuts target the exact selected queue, including spaces and UNC names");
                Check(!preferences.UseShellExecute && !queueCommand.UseShellExecute, "printer shortcuts do not invoke a command shell");
                string? queue = available.FirstOrDefault(PrintGeometry.IsMicrosoftPdfQueue);
                if (queue is null)
                    Log("SKIP: real Microsoft Print to PDF driver not installed");
                else
                {
                    printers.SelectedItem = queue;
                    await UpdatePrinterAsync();
                    Check(paper.Items.Count > 1, "PDF printer paper capabilities");
                    Check(tray.Items.Count >= 1, "printer tray control populated");
                    layoutMode.SelectedIndex = (int)LayoutMode.TwoPlusOne;
                    EnsurePresetDuplex();
                    await RebuildPreviewAsync(0);
                    var folder = await StorageFolder.GetFolderFromPathAsync(fixtures);
                    var output = await folder.CreateFileAsync("output.pdf");
                    string snapshotRoot = Path.Combine(fixtures, "pdf-snapshots");
                    var saved = await CreatePrintedPdfAsync(queue, 2, sheetLayout!, renderedOptions!, output, snapshotRoot);
                    Check(saved is not null && Directory.GetFiles(saved, "Side-*.png").Length == sheetLayout!.SideCount,
                        "real PDF output publishes one snapshot per printed side across two copies");
                    var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(output);
                    Check(pdf.PageCount == (uint)(sheetLayout!.SideCount * 2), "real PDF driver output, asymmetric sides and two copies");
                    var again = await folder.CreateFileAsync("again.pdf");
                    await CreatePrintedPdfAsync(queue, 1, sheetLayout!, renderedOptions!, again, snapshotRoot);
                    Check(source.Count == 6 && previewReady && !closing, "repeat PDF printing retains open workspace");
                }
                passed = true;
            });
            if (!passed) throw new InvalidOperationException(status.Text);
        }
        catch (Exception error)
        {
            passed = false;
            Log("FAIL: " + error);
        }
        finally
        {
            try { Directory.Delete(fixtures, true); }
            catch (Exception error) { Log("Fixture cleanup: " + error.Message); }
            File.WriteAllText(done, passed ? "PASS" : "FAIL");
        }
    }

    private static void WriteFixturePdf(string path)
    {
        // A tiny valid single-page PDF with a vector rectangle, no external library.
        var text = new System.Text.StringBuilder("%PDF-1.4\n");
        string content = "0 0 1 rg 20 20 100 150 re f\n";
        string[] objects = [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream"
        ];
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(text.Length);
            text.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = text.Length;
        text.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets) text.Append($"{offset:D10} 00000 n \n");
        text.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(path, text.ToString(), System.Text.Encoding.ASCII);
    }
}
