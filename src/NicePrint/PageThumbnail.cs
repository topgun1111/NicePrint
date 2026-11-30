using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using NicePrint.Core;

namespace NicePrint;

internal static class PageThumbnail
{
    public static byte[] Render(WorkspacePage<PreviewDocument> page)
    {
        using var source = page.Source.RenderAsync(page.SourceIndex, 144).GetAwaiter().GetResult();
        using var input = source.AsStreamForRead();
        using var image = Image.FromStream(input);
        using var bitmap = new Bitmap(100, 136);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.White);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(image, PrintGeometry.Fit(image.Size, new RectangleF(2, 2, 96, 132)));
        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Png);
        return output.ToArray();
    }
}
