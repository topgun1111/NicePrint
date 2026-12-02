using System.Drawing;
using System.Drawing.Imaging;
using Windows.Storage;

namespace NicePrint;

internal sealed class PrintSnapshots : IDisposable
{
    public static string Root => Path.Combine(ApplicationData.Current.LocalFolder.Path, "Print Snapshots");

    private readonly string destination;
    private readonly string staging;
    private bool failed;

    public PrintSnapshots(string? root = null)
    {
        root ??= Root;
        var name = FormattableString.Invariant($"Print-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}");
        destination = Path.Combine(root, name);
        staging = Path.Combine(root, ".pending-" + name);
    }

    public void Capture(int side, PaperArea paper, Action<Graphics> draw)
    {
        if (failed)
            return;

        try
        {
            Directory.CreateDirectory(staging);
            const int dpi = 300;
            using var bitmap = new Bitmap((int)Math.Ceiling(paper.Size.Width * dpi / 100),
                (int)Math.Ceiling(paper.Size.Height * dpi / 100), PixelFormat.Format24bppRgb);
            bitmap.SetResolution(dpi, dpi);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.White);
                // Use the same hundredths-of-an-inch coordinates as the printer.
                graphics.PageUnit = GraphicsUnit.Inch;
                graphics.PageScale = 0.01f;
                graphics.SetClip(paper.Printable);
                draw(graphics);
            }
            string filename = FormattableString.Invariant($"Side-{side + 1:D10}.png");
            using var output = File.Create(Path.Combine(staging, filename));
            bitmap.Save(output, ImageFormat.Png);
        }
        catch (Exception error)
        {
            RecordFailure(error);
        }
    }

    public string? Publish(string title)
    {
        if (failed)
            return null;
        try
        {
            File.WriteAllText(Path.Combine(staging, "title.txt"), title);
            Directory.Move(staging, destination);
            return destination;
        }
        catch (Exception error)
        {
            RecordFailure(error);
            return null;
        }
    }

    private void RecordFailure(Exception error)
    {
        failed = true;
        System.Diagnostics.Trace.TraceWarning("Print snapshot: {0}", error);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Print snapshot cleanup: {0}", error);
        }
    }
}
