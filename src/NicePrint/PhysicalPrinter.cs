using System.Drawing;
using System.Drawing.Printing;
using NicePrint.Core;

namespace NicePrint;

internal sealed record PaperChoice(string Name, int RawKind, int Width, int Height)
{
    public override string ToString() => Name;
}

internal sealed record TrayChoice(string Name, int RawKind)
{
    public override string ToString() => Name;
}

internal static class PhysicalPrinter
{
    public static PaperChoice A4 { get; } = new("A4", (int)PaperKind.A4, 827, 1169);
    public static PaperChoice Letter { get; } = new("Letter", (int)PaperKind.Letter, 850, 1100);

    public static PaperChoice[] GetPaperOptions(string? queue)
    {
        if (queue is null)
            return [A4, Letter];
        var settings = GetPrinter(queue);
        return settings.PaperSizes.Cast<PaperSize>()
            .Where(paper => paper.Width > 0 && paper.Height > 0)
            .Select(paper => new PaperChoice(paper.PaperName, paper.RawKind, paper.Width, paper.Height))
            .Distinct().ToArray();
    }

    public static TrayChoice[] GetTrayOptions(string? queue)
    {
        if (queue is null)
            return [];
        return GetPrinter(queue).PaperSources.Cast<PaperSource>()
            .Where(source => !string.IsNullOrWhiteSpace(source.SourceName))
            .Select(source => new TrayChoice(source.SourceName, source.RawKind))
            .Distinct().ToArray();
    }

    public static PaperArea Measure(string? queue, PaperChoice? choice, bool landscape, TrayChoice? tray = null)
    {
        if (queue is not null)
        {
            var printer = GetPrinter(queue);
            var settings = ConfigurePage(printer.DefaultPageSettings, printer, choice, landscape, tray);
            return Describe(settings);
        }

        var paper = choice ?? A4;
        var size = landscape ? new SizeF(paper.Height, paper.Width) : new SizeF(paper.Width, paper.Height);
        const float margin = 20;
        return new PaperArea(size, new RectangleF(margin, margin, size.Width - 2 * margin, size.Height - 2 * margin));
    }

    public static Task SubmitAsync(PageWorkspace<PreviewDocument> source, string queue, string title, short copies, Duplex duplex,
        SheetLayout layout, LayoutOptions options, PaperChoice? paper, TrayChoice? tray, PrintSnapshots snapshots, string? outputPdf = null)
    {
        bool pdf = PrintGeometry.IsMicrosoftPdfQueue(queue);
        if (pdf != (outputPdf is not null))
            throw new InvalidOperationException("Select a PDF output filename before printing to Microsoft Print to PDF.");
        return Task.Run(() =>
        {
            using var job = new PrintDocument
            {
                DocumentName = title,
                PrintController = new StandardPrintController(),
                PrinterSettings = GetPrinter(queue),
                OriginAtMargins = false
            };
            if (pdf)
            {
                // Suppress the driver's unowned save prompt. Render all front/back
                // sides into the PDF, with collated copies generated in software.
                job.PrinterSettings.PrintToFile = true;
                job.PrinterSettings.PrintFileName = outputPdf!;
                job.PrinterSettings.Copies = 1;
                if (job.PrinterSettings.CanDuplex)
                    job.PrinterSettings.Duplex = Duplex.Simplex;
            }
            else
            {
                if (copies > Math.Max(1, (int)job.PrinterSettings.MaximumCopies))
                    throw new InvalidOperationException("The printer does not support that many copies.");
                if (duplex != Duplex.Simplex && !job.PrinterSettings.CanDuplex)
                    throw new InvalidOperationException("The selected printer does not support double-sided printing.");
                job.PrinterSettings.Copies = copies;
                if (job.PrinterSettings.CanDuplex)
                    job.PrinterSettings.Duplex = duplex;
            }

            int printed = 0;
            int totalSides = checked(layout.SideCount * (pdf ? copies : 1));
            // Resolve and validate all sheet plans before opening the spool job.
            // Reuse both driver measurements across the job, and compute each
            // physical sheet only once (front and back share its orientation).
            var areas = new Dictionary<bool, PaperArea>();
            PaperArea MeasureArea(bool landscape)
            {
                if (!areas.TryGetValue(landscape, out var area))
                    areas[landscape] = area = Measure(queue, paper, landscape, tray);
                return area;
            }
            var plans = new SheetPlan[layout.SideCount];
            for (int i = 0; i < layout.SideCount; i++)
            {
                int first = layout.OrientationSide(i);
                var plan = plans[i] = first == i
                    ? SheetRenderer.Plan(source, layout, i, landscape => MeasureArea(landscape).Printable)
                    : plans[first];
                layout.Place(i, MeasureArea(plan.Landscape).Printable, plan.Landscape, plan.GridFor(i, first));
            }

            ConfigurePage(job.DefaultPageSettings, job.PrinterSettings, paper, plans[0].Landscape, tray);
            job.QueryPageSettings += (_, args) =>
            {
                int side = printed % layout.SideCount;
                ConfigurePage(args.PageSettings, job.PrinterSettings, paper, plans[side].Landscape, tray);
            };
            job.PrintPage += (_, args) =>
            {
                int side = printed % layout.SideCount;
                var graphics = args.Graphics ?? throw new InvalidOperationException("No printer graphics surface was provided.");
                var paperArea = Describe(args.PageSettings);
                var area = paperArea.Printable;
                var arrangement = plans[side].GridFor(side, layout.OrientationSide(side));
                var landscape = args.PageSettings.Landscape;
                var dpi = Math.Min(300, Math.Max(graphics.DpiX, graphics.DpiY));
                void DrawSide(Graphics surface) =>
                    SheetRenderer.Draw(surface, source, layout, options, side, area, landscape, dpi,
                        arrangement: arrangement);
                var state = graphics.Save();
                try
                {
                    // The driver starts at the printable area's origin. The preview uses the paper's origin.
                    graphics.TranslateTransform(-area.X, -area.Y);
                    DrawSide(graphics);
                }
                finally { graphics.Restore(state); }
                if (printed < layout.SideCount)
                    snapshots.Capture(side, paperArea, DrawSide);
                args.HasMorePages = ++printed < totalSides;
            };
            job.Print();
            if (printed != totalSides)
                throw new InvalidOperationException("Windows did not accept all sides of the print job.");
        });
    }

    private static PrinterSettings GetPrinter(string queue)
    {
        if (PrintGeometry.IsNicePrintQueue(queue))
            throw new ArgumentException("Choose a different output printer.", nameof(queue));
        var settings = new PrinterSettings { PrinterName = queue };
        if (!settings.IsValid)
            throw new InvalidPrinterException(settings);
        return settings;
    }

    private static PageSettings ConfigurePage(PageSettings settings, PrinterSettings printer, PaperChoice? choice, bool landscape, TrayChoice? tray)
    {
        // Use the original driver object, including custom bin identifiers. Never silently
        // fall back to another source when the user has selected a specific tray.
        if (tray is not null)
        {
            settings.PaperSource = printer.PaperSources.Cast<PaperSource>().FirstOrDefault(item =>
                item.RawKind == tray.RawKind && string.Equals(item.SourceName, tray.Name, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Paper source '{tray.Name}' is no longer available. Refresh printers and choose a tray.");
        }
        if (choice is not null &&
            (settings.PaperSize.RawKind != choice.RawKind || settings.PaperSize.Width != choice.Width ||
                settings.PaperSize.Height != choice.Height))
        {
            settings.PaperSize = printer.PaperSizes.Cast<PaperSize>().FirstOrDefault(item =>
                item.RawKind == choice.RawKind && item.Width == choice.Width && item.Height == choice.Height)
                ?? throw new InvalidOperationException("The selected paper size is no longer available on this printer.");
        }
        settings.Landscape = landscape;
        return settings;
    }

    private static PaperArea Describe(PageSettings settings)
    {
        var size = settings.Bounds.Size;
        var area = PrintGeometry.PrintableOnSheet(size, settings.PrintableArea);
        if (area.Width <= 0 || area.Height <= 0)
            throw new InvalidOperationException("The printer reported no printable area for this paper size.");
        return new PaperArea(size, area);
    }
}
