using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using NicePrint.Core;

namespace NicePrint;

internal readonly record struct PaperArea(SizeF Size, RectangleF Printable);

internal static class SheetRenderer
{
    public static bool IsLandscape(PreviewDocument source, SheetLayout layout, int side)
    {
        int index = layout.PageIndexes(layout.OrientationSide(side)).FirstOrDefault(page => page >= 0, -1);
        return layout.IsLandscape(index < 0 ? SizeF.Empty : source.GetSizeAsync(index).GetAwaiter().GetResult());
    }

    public static byte[] Preview(PreviewDocument source, SheetLayout layout, LayoutOptions options, int side,
        string? queue, PaperChoice? choice)
    {
        bool landscape = IsLandscape(source, layout, side);
        var paper = PhysicalPrinter.Measure(queue, choice, landscape);
        float scale = 1300 / Math.Max(paper.Size.Width, paper.Size.Height);
        using var bitmap = new Bitmap((int)Math.Ceiling(paper.Size.Width * scale),
            (int)Math.Ceiling(paper.Size.Height * scale));
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.White);
        graphics.ScaleTransform(scale, scale);
        Draw(graphics, source, layout, options, side, paper.Printable, landscape, scale * 100);
        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    public static void Draw(Graphics graphics, PreviewDocument source, SheetLayout layout,
        LayoutOptions options, int side, RectangleF area, bool landscape, float dpi)
    {
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using var attributes = CreateColorAttributes(options);
        using var border = new Pen(Color.Gray, 0.55f);
        using var labelFont = new Font("Segoe UI", 7f, FontStyle.Regular, GraphicsUnit.Point);
        foreach (var slot in layout.Place(side, area, landscape))
        {
            if (slot.PageIndex < 0)
                continue;
            var content = slot.Bounds;
            bool showTag = options.PageTags && !options.IsBypass && content.Height > 24;
            if (showTag)
                content.Height -= 19;
            // Leave room for the border stroke entirely inside the printable area.
            if (options.Borders && !options.IsBypass && content.Width > 3 && content.Height > 3)
                content.Inflate(-1, -1);
            var size = source.GetSizeAsync(slot.PageIndex).GetAwaiter().GetResult();
            var target = PrintGeometry.Fit(size, content, options.IsBypass || options.Enlarge);
            int pixels = (int)Math.Clamp(Math.Ceiling(Math.Max(target.Width, target.Height) * dpi / 100), 1, 6000);
            using var rendered = source.RenderAsync(slot.PageIndex, pixels).GetAwaiter().GetResult();
            using var input = rendered.AsStreamForRead();
            using var image = Image.FromStream(input, useEmbeddedColorManagement: true, validateImageData: true);
            graphics.DrawImage(image,
                [new PointF(target.Left, target.Top), new PointF(target.Right, target.Top), new PointF(target.Left, target.Bottom)],
                new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, attributes);
            if (options.Borders && !options.IsBypass)
                graphics.DrawRectangle(border, target.X, target.Y, target.Width, target.Height);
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
