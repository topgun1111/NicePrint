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
                        if (!previewReady || resizePreview is not { BitmapBytes.Length: > 0 })
                            throw new InvalidOperationException("Render failed: " + mode + " side " + side);
                    }
                    Check(true, "render every side: " + mode);
                }

                layoutMode.SelectedIndex = (int)LayoutMode.One;
                orientation.SelectedIndex = (int)SheetOrientation.Portrait;
                sides.SelectedIndex = 0;
                await RebuildPreviewAsync(0);
                var cachedFirstSide = resizePreview!;
                var cachedFirstBitmap = preview.Source;
                int measuredAreas = previewPaperAreas.Count;
                await ShowPageAsync(1);
                await ShowPageAsync(0);
                Check(ReferenceEquals(resizePreview, cachedFirstSide) && ReferenceEquals(preview.Source, cachedFirstBitmap) &&
                    recentPreviews.Count == 2, "revisited sides reuse the rendered preview and decoded bitmap");
                Check(measuredAreas > 0 && previewPaperAreas.Count == measuredAreas, "new sides reuse the printer measurements for the same layout");
                note.Text = "Preview cache test";
                await ApplyNoteAsync();
                Check(!ReferenceEquals(resizePreview, cachedFirstSide), "page edits invalidate the cached side");
                note.Text = "";
                await ApplyNoteAsync();
                var png = resizePreview!.EncodePng();
                using (var pngStream = new MemoryStream(png))
                using (var image = D.Image.FromStream(pngStream))
                {
                    Check(image.RawFormat.Equals(Imaging.ImageFormat.Png), "sheet previews export valid PNG files");
                    Check(Math.Max(image.Width, image.Height) >= 2560, "PNG export retains HD sheet preview resolution");
                }

                orientation.SelectedIndex = (int)SheetOrientation.Auto;
                layoutMode.SelectedIndex = (int)LayoutMode.TwoAcross;
                sides.SelectedIndex = 0;
                await UpdateWorkspaceAsync(0);
                var across = resizePreview!;
                Check(AdjacentPage(across, across.Slots[0], 1, 0) == 1 &&
                    AdjacentPage(across, across.Slots[1], -1, 0) == 0 &&
                    AdjacentPage(across, across.Slots[0], 0, 1) == -1, "2-up horizontal moves follow slots");
                var first = source[0];
                await SwapPreviewPagesAsync(0, 1);
                Check(ReferenceEquals(source[1], first) && pages.SelectedIndex == 1, "preview swap moves page and selection");
                await SwapPreviewPagesAsync(1, 0);
                layoutMode.SelectedIndex = (int)LayoutMode.TwoStacked;
                await RebuildPreviewAsync(0);
                var stacked = resizePreview!;
                Check(AdjacentPage(stacked, stacked.Slots[0], 0, 1) == 1 &&
                    AdjacentPage(stacked, stacked.Slots[1], 0, -1) == 0 &&
                    AdjacentPage(stacked, stacked.Slots[0], 1, 0) == -1, "2-up vertical moves follow slots");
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
                layoutMode.SelectedIndex = (int)LayoutMode.Custom;
                sides.SelectedIndex = 2;
                frontColumns.SelectedIndex = 1;
                frontRows.SelectedIndex = 1;
                backColumns.SelectedIndex = 1;
                backRows.SelectedIndex = 0;
                source.SetPlacement(0, new D.RectangleF(.1f, .2f, .6f, .7f));
                await RebuildPreviewAsync(0);
                var settings = GetSnapshotSettings(renderedOptions!, printers.SelectedItem as string, 3);
                var expected = Enumerable.Range(0, source.Count).Select(i => source[i]).ToArray();
                string snapshot = await Task.Run(() => SaveSnapshot(fixtures, sheetLayout!, settings));
                using (var archive = System.IO.Compression.ZipFile.OpenRead(snapshot))
                {
                    var thumbnail = archive.Entries[0];
                    Check(thumbnail.FullName == PrintSnapshot.ThumbnailName && thumbnail.Length == thumbnail.CompressedLength,
                        "snapshot starts with an uncompressed Explorer thumbnail");
                    using var thumbnailStream = thumbnail.Open();
                    using var previewImage = D.Image.FromStream(thumbnailStream);
                    Check(Math.Max(previewImage.Width, previewImage.Height) == 512, "snapshot thumbnail is bounded to 512 pixels");
                }
                var (savedSettings, savedPages, hasThumbnail) = await PrintSnapshot.LoadAsync(
                    await StorageFile.GetFileFromPathAsync(snapshot), workspaceFolder);
                string olderSnapshot = await Task.Run(() => PrintSnapshot.Save(fixtures, source, settings, null));
                var oldFile = await StorageFile.GetFileFromPathAsync(olderSnapshot);
                var (_, olderPages, oldHasThumbnail) = await PrintSnapshot.LoadAsync(oldFile, workspaceFolder);
                Check(hasThumbnail && !oldHasThumbnail && olderPages.Length == expected.Length,
                    "older snapshots still load without a thumbnail");
                await Task.Run(() => PrintSnapshot.AddThumbnail(olderSnapshot,
                    () => SheetRenderer.SnapshotThumbnail(source, sheetLayout!, settings.Layout, null, settings.Paper, null)));
                var updated = await PrintSnapshot.LoadAsync(await StorageFile.GetFileFromPathAsync(olderSnapshot), workspaceFolder);
                Check(updated.HasThumbnail && updated.Settings == settings && updated.Pages.Length == expected.Length,
                    "an older snapshot can gain a thumbnail while preserving the job");
                string shellFixture = Path.Combine(local, "NicePrint-shell-test.niceprint");
                File.Copy(olderSnapshot, shellFixture, overwrite: true);
                Check(savedSettings == settings && savedPages.Length == expected.Length &&
                    savedPages.Zip(expected).All(pair => (pair.First with { Source = pair.Second.Source }) == pair.Second),
                    "snapshot preserves custom grids, duplex, copies, order, notes, rotation, and manual sizing");
                Check(savedPages[0].Source.LocalPath != expected[0].Source.LocalPath &&
                    ReferenceEquals(savedPages[0].Source, savedPages[2].Source), "snapshot embeds and deduplicates original sources");
                await RestoreSnapshotAsync(savedSettings, savedPages);
                Check(previewReady && source.Count == 6 && copies.Value == 3 &&
                    renderedOptions == savedSettings.Layout, "reopened snapshot renders as an editable job");
                await RemovePageAsync(0);
                Check(source.Count == 5, "snapshot pages can be removed");
                await RestorePageAsync();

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
                    await CreatePrintedPdfAsync(queue, 2, sheetLayout!, renderedOptions!, output);
                    var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(output);
                    Check(pdf.PageCount == (uint)(sheetLayout!.SideCount * 2), "real PDF driver output, asymmetric sides and two copies");
                    var again = await folder.CreateFileAsync("again.pdf");
                    await CreatePrintedPdfAsync(queue, 1, sheetLayout!, renderedOptions!, again);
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
