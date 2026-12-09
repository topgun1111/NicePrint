using System.Drawing;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace NicePrint;

internal sealed class PreviewDocument
{
    private readonly PdfDocument? pdf;
    private readonly StorageFile file;
    private SizeF? imageSize;
    public string LocalPath => file.Path;
    public int Count => pdf is null ? 1 : checked((int)pdf.PageCount);

    private PreviewDocument(StorageFile file, PdfDocument? pdf)
    {
        this.file = file;
        this.pdf = pdf;
    }

    public static async Task<PreviewDocument> OpenAsync(StorageFile file)
    {
        PdfDocument? pdf = null;
        if (file.FileType.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            pdf = await PdfDocument.LoadFromFileAsync(file);
            if (pdf.PageCount == 0)
                throw new InvalidDataException("The PDF contains no pages.");
        }
        var document = new PreviewDocument(file, pdf);
        // Reject unreadable images before they can poison the entire workspace.
        if (pdf is null)
            await document.GetSizeAsync(0);
        return document;
    }

    // PDF dimensions are in 1/96-inch units. Printer layout uses 1/100-inch units.
    public async Task<SizeF> GetSizeAsync(int index)
    {
        if (pdf is not null)
        {
            using var page = pdf.GetPage(checked((uint)index));
            return new SizeF((float)(page.Size.Width * 100 / 96), (float)(page.Size.Height * 100 / 96));
        }

        if (imageSize is SizeF cached)
            return cached;
        using var stream = await file.OpenStreamForReadAsync();
        using var image = Image.FromStream(stream, useEmbeddedColorManagement: true, validateImageData: true);
        float xDpi = image.HorizontalResolution;
        float yDpi = image.VerticalResolution;
        if (!float.IsFinite(xDpi) || xDpi <= 0) xDpi = 96;
        if (!float.IsFinite(yDpi) || yDpi <= 0) yDpi = 96;
        imageSize = new SizeF(image.Width * 100 / xDpi, image.Height * 100 / yDpi);
        return imageSize.Value;
    }

    public async Task<IRandomAccessStream> RenderAsync(int index, int maxPixels)
    {
        if (pdf is null)
            return await file.OpenAsync(FileAccessMode.Read);

        using var page = pdf.GetPage(checked((uint)index));
        var size = page.Size;
        double scale = maxPixels / Math.Max(size.Width, size.Height);
        if (!double.IsFinite(scale) || scale <= 0)
            throw new InvalidDataException("The PDF page dimensions are invalid.");
        var stream = new InMemoryRandomAccessStream();
        try
        {
            await page.RenderToStreamAsync(stream, new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Max(1, Math.Round(size.Width * scale)),
                DestinationHeight = (uint)Math.Max(1, Math.Round(size.Height * scale))
            });
            stream.Seek(0);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
