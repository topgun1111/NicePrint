using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using NicePrint.Core;

namespace NicePrint;

internal readonly record struct PaperArea(SizeF Size, RectangleF Printable);

internal readonly record struct PreviewSlot(int PageIndex, RectangleF Bounds, RectangleF Content, RectangleF Target);
internal sealed record SheetPreview(byte[] BitmapBytes, SizeF CoordinateSize, PreviewSlot[] Slots)
{
    public byte[] EncodePng()
    {
        using var input = new MemoryStream(BitmapBytes, writable: false);
        using var image = Image.FromStream(input);
        using var output = new MemoryStream();
        image.Save(output, ImageFormat.Png);
        return output.ToArray();
    }
}

internal static class SheetRenderer
{
    private const int PreviewLongEdgePixels = 2560;

    public static SheetPlan Plan(PageWorkspace<PreviewDocument> source, SheetLayout layout, int side,
        Func<bool, RectangleF> printable)
    {
        // Use original dimensions so manual rotation of one page does not silently
        // change the paper orientation or move other pages into different slots.
        return layout.BestFit(side, index =>
        {
            var page = source[index];
            return page.Source.GetSizeAsync(page.SourceIndex).GetAwaiter().GetResult();
        }, printable);
    }

    private static SizeF OrientedSize(WorkspacePage<PreviewDocument> page)
    {
        var size = page.Source.GetSizeAsync(page.SourceIndex).GetAwaiter().GetResult();
        return page.QuarterTurns % 2 == 0 ? size : new SizeF(size.Height, size.Width);
    }

    public static SheetPreview Preview(PageWorkspace<PreviewDocument> source, SheetLayout layout, LayoutOptions options, int side,
        Func<bool, PaperArea> measure)
    {
        var plan = Plan(source, layout, side, landscape => measure(landscape).Printable);
        bool landscape = plan.Landscape;
        var paper = measure(landscape);
        float scale = PreviewLongEdgePixels / Math.Max(paper.Size.Width, paper.Size.Height);
        using var bitmap = new Bitmap((int)Math.Ceiling(paper.Size.Width * scale),
            (int)Math.Ceiling(paper.Size.Height * scale), PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.White);
        graphics.ScaleTransform(scale, scale);
        var slots = new List<PreviewSlot>();
        Draw(graphics, source, layout, options, side, paper.Printable, landscape, scale * 100, slots,
            plan.GridFor(side, layout.OrientationSide(side)));
        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Bmp);
        return new SheetPreview(output.ToArray(), new SizeF(bitmap.Width / scale, bitmap.Height / scale), slots.ToArray());
    }

    public static byte[] SnapshotThumbnail(PageWorkspace<PreviewDocument> source, SheetLayout layout,
        LayoutOptions options, string? queue, PaperChoice? choice, TrayChoice? tray)
    {
        var portrait = PhysicalPrinter.Measure(queue, choice, false, tray);
        var landscape = PhysicalPrinter.Measure(queue, choice, true, tray);
        var plan = Plan(source, layout, 0, rotated => (rotated ? landscape : portrait).Printable);
        var paper = plan.Landscape ? landscape : portrait;
        float scale = 512 / Math.Max(paper.Size.Width, paper.Size.Height);
        using var bitmap = new Bitmap(Math.Clamp((int)Math.Round(paper.Size.Width * scale), 1, 512),
            Math.Clamp((int)Math.Round(paper.Size.Height * scale), 1, 512), PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
            graphics.ScaleTransform(scale, scale);
            Draw(graphics, source, layout, options, 0, paper.Printable, plan.Landscape, scale * 100,
                arrangement: plan.GridFor(0, layout.OrientationSide(0)));
        }
        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Bmp);
        return output.ToArray();
    }

    public static void Draw(Graphics graphics, PageWorkspace<PreviewDocument> source, SheetLayout layout,
        LayoutOptions options, int side, RectangleF area, bool landscape, float dpi, List<PreviewSlot>? previewSlots = null, PageGrid? arrangement = null)
    {
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using var attributes = CreateColorAttributes(options);
        using var border = new Pen(Color.Gray, 0.55f);
        using var labelFont = new Font("Segoe UI", 7f, FontStyle.Regular, GraphicsUnit.Point);
        foreach (var slot in layout.Place(side, area, landscape, arrangement))
        {
            if (slot.PageIndex < 0)
                continue;
            var page = source[slot.PageIndex];
            var content = slot.Bounds;
            bool showNote = !options.IsBypass && page.Note.Length > 0 && content.Height >= 70;
            if (showNote)
                content.Height -= 38;
            bool showTag = options.PageTags && !options.IsBypass && content.Height > 24;
            if (showTag)
                content.Height -= 19;
            // Leave room for the border stroke entirely inside the printable area.
            if (options.Borders && !options.IsBypass && content.Width > 3 && content.Height > 3)
                content.Inflate(-1, -1);
            var size = OrientedSize(page);
            var target = !options.IsBypass && page.Placement is { } placement
                ? PagePlacement.Resolve(placement, content)
                : PrintGeometry.Fit(size, content, options.IsBypass || options.Enlarge);
            previewSlots?.Add(new PreviewSlot(slot.PageIndex, slot.Bounds, content, target));
            int pixels = (int)Math.Clamp(Math.Ceiling(Math.Max(target.Width, target.Height) * dpi / 100), 1, 6000);
            using var rendered = page.Source.RenderAsync(page.SourceIndex, pixels).GetAwaiter().GetResult();
            using var input = rendered.AsStreamForRead();
            using var image = Image.FromStream(input, useEmbeddedColorManagement: true, validateImageData: true);
            if (page.QuarterTurns != 0)
                image.RotateFlip((RotateFlipType)page.QuarterTurns);
            graphics.DrawImage(image,
                [new PointF(target.Left, target.Top), new PointF(target.Right, target.Top), new PointF(target.Left, target.Bottom)],
                new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, attributes);
            if (options.Borders && !options.IsBypass)
                graphics.DrawRectangle(border, target.X, target.Y, target.Width, target.Height);
            if (showNote)
            {
                using var noteFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter };
                graphics.DrawString(page.Note, labelFont, Brushes.Black,
                    new RectangleF(slot.Bounds.Left, slot.Bounds.Bottom - (showTag ? 53 : 36),
                        slot.Bounds.Width, 36), noteFormat);
            }
            if (showTag)
                graphics.DrawString($"Page {slot.PageIndex + 1}", labelFont, Brushes.Black,
                    new RectangleF(slot.Bounds.Left, slot.Bounds.Bottom - 17, slot.Bounds.Width, 17));
        }
    }

    private static ImageAttributes CreateColorAttributes(LayoutOptions options)
    {
        var attributes = new ImageAttributes();
        if (options.IsBypass || (!options.Grayscale && !options.Lighten))
            return attributes;

        float scale = options.Lighten ? 0.72f : 1;
        float offset = 1 - scale;
        var matrix = options.Grayscale
            ? new ColorMatrix([
                [0.2126f * scale, 0.2126f * scale, 0.2126f * scale, 0, 0],
                [0.7152f * scale, 0.7152f * scale, 0.7152f * scale, 0, 0],
                [0.0722f * scale, 0.0722f * scale, 0.0722f * scale, 0, 0],
                [0, 0, 0, 1, 0], [offset, offset, offset, 0, 1]])
            : new ColorMatrix([
                [scale, 0, 0, 0, 0], [0, scale, 0, 0, 0], [0, 0, scale, 0, 0],
                [0, 0, 0, 1, 0], [offset, offset, offset, 0, 1]]);
        attributes.SetColorMatrix(matrix);
        return attributes;
    }
}
