using System.Drawing;
using System.Drawing.Printing;
using NicePrint.Core;

namespace NicePrint;

internal static class PhysicalPrinter
{
    public static Task SubmitAsync(PreviewDocument source, string queue, string title, short copies, Duplex duplex)
    {
        if (PrintGeometry.IsNicePrintQueue(queue))
            throw new ArgumentException("Choose a different output printer.", nameof(queue));

        return Task.Run(() =>
        {
            using var job = new PrintDocument
            {
                DocumentName = title,
                PrintController = new StandardPrintController(),
                PrinterSettings = new PrinterSettings { PrinterName = queue },
                OriginAtMargins = false
            };
            if (!job.PrinterSettings.IsValid)
                throw new InvalidPrinterException(job.PrinterSettings);
            if (copies > Math.Max(1, (int)job.PrinterSettings.MaximumCopies))
                throw new InvalidOperationException("The printer does not support that many copies.");
            if (duplex != Duplex.Simplex && !job.PrinterSettings.CanDuplex)
                throw new InvalidOperationException("The selected printer does not support double-sided printing.");
            job.PrinterSettings.Copies = copies;
            if (job.PrinterSettings.CanDuplex)
                job.PrinterSettings.Duplex = duplex;

            int index = 0;
            Image? image = null;
            Windows.Storage.Streams.IRandomAccessStream? rendered = null;
            Stream? imageStream = null;
            void ReleasePage()
            {
                image?.Dispose();
                imageStream?.Dispose();
                rendered?.Dispose();
                image = null;
                imageStream = null;
                rendered = null;
            }

            job.QueryPageSettings += (_, args) =>
            {
                ReleasePage();
                // A4 at 300 dpi is about 3508 pixels along its long edge.
                rendered = source.RenderAsync(index, 3508).GetAwaiter().GetResult();
                imageStream = rendered.AsStreamForRead();
                image = Image.FromStream(imageStream, useEmbeddedColorManagement: true, validateImageData: true);
                args.PageSettings.Landscape = image.Width > image.Height;
            };

            job.PrintPage += (_, args) =>
            {
                var graphics = args.Graphics ?? throw new InvalidOperationException("No printer graphics surface was provided.");
                var page = image ?? throw new InvalidOperationException("No page was rendered.");
                var area = args.PageSettings.PrintableArea;
                bool landscape = args.PageSettings.Landscape;
                // Some drivers report portrait PageSettings.PrintableArea for landscape pages.
                if ((area.Width > area.Height) != landscape && area.Width != area.Height)
                    area = new RectangleF(area.Y, area.X, area.Height, area.Width);
                var target = PrintGeometry.Fit(page.Size, new RectangleF(0, 0, area.Width, area.Height));
                graphics.FillRectangle(Brushes.White, target);
                graphics.DrawImage(page, target);
                args.HasMorePages = ++index < source.Count;
            };

            try { job.Print(); }
            finally { ReleasePage(); }
        });
    }
}
