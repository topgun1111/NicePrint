using System.Drawing;
using System.Drawing.Printing;
using NicePrint.Core;

namespace NicePrint;

internal sealed record PaperChoice(string Name, int RawKind, int Width, int Height)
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

    public static PaperArea Measure(string? queue, PaperChoice? choice, bool landscape)
    {
        if (queue is not null)
        {
            var printer = GetPrinter(queue);
            var settings = ConfigurePage(printer.DefaultPageSettings, printer, choice, landscape);
            return Describe(settings);
        }

        var paper = choice ?? A4;
        var size = landscape ? new SizeF(paper.Height, paper.Width) : new SizeF(paper.Width, paper.Height);
        const float margin = 20;
        return new PaperArea(size, new RectangleF(margin, margin, size.Width - 2 * margin, size.Height - 2 * margin));
    }

    public static Task SubmitAsync(PageWorkspace<PreviewDocument> source, string queue, string title, short copies, Duplex duplex,
        SheetLayout layout, LayoutOptions options, PaperChoice? paper)
    {
        return Task.Run(() =>
        {
            using var job = new PrintDocument
            {
                DocumentName = title,
                PrintController = new StandardPrintController(),
                PrinterSettings = GetPrinter(queue),
                OriginAtMargins = false
            };
            if (copies > Math.Max(1, (int)job.PrinterSettings.MaximumCopies))
                throw new InvalidOperationException("The printer does not support that many copies.");
            if (duplex != Duplex.Simplex && !job.PrinterSettings.CanDuplex)
                throw new InvalidOperationException("The selected printer does not support double-sided printing.");
            job.PrinterSettings.Copies = copies;
            if (job.PrinterSettings.CanDuplex)
                job.PrinterSettings.Duplex = duplex;

            int side = 0;
            // Validate all side geometries before opening the destination spool job.
            var firstLandscape = SheetRenderer.IsLandscape(source, layout, 0);
            ConfigurePage(job.DefaultPageSettings, job.PrinterSettings, paper, firstLandscape);
            var firstArea = Describe(job.DefaultPageSettings);
            bool mayMix = !options.IsBooklet && (options.Orientation == SheetOrientation.Auto || options.IsBypass);
            PaperArea? otherArea = null;
            for (int i = 0; i < layout.SideCount; i++)
            {
                bool landscape = mayMix ? SheetRenderer.IsLandscape(source, layout, i) : firstLandscape;
                var area = landscape == firstLandscape ? firstArea : otherArea ??= Measure(queue, paper, landscape);
                layout.Place(i, area.Printable, landscape);
            }

            job.QueryPageSettings += (_, args) =>
            {
                bool landscape = SheetRenderer.IsLandscape(source, layout, side);
                ConfigurePage(args.PageSettings, job.PrinterSettings, paper, landscape);
            };
            job.PrintPage += (_, args) =>
            {
                var graphics = args.Graphics ?? throw new InvalidOperationException("No printer graphics surface was provided.");
                var area = Describe(args.PageSettings).Printable;
                var state = graphics.Save();
                try
                {
                    // The driver starts at the printable area's origin. The preview uses the paper's origin.
                    graphics.TranslateTransform(-area.X, -area.Y);
                    SheetRenderer.Draw(graphics, source, layout, options, side, area,
                        args.PageSettings.Landscape, Math.Min(300, Math.Max(graphics.DpiX, graphics.DpiY)));
                }
                finally { graphics.Restore(state); }
                args.HasMorePages = ++side < layout.SideCount;
            };
            job.Print();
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

    private static PageSettings ConfigurePage(PageSettings settings, PrinterSettings printer, PaperChoice? choice, bool landscape)
    {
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
        var area = RectangleF.Intersect(settings.PrintableArea, new RectangleF(0, 0, size.Width, size.Height));
        if (area.Width <= 0 || area.Height <= 0)
            throw new InvalidOperationException("The printer reported no printable area for this paper size.");
        return new PaperArea(size, area);
    }
}
