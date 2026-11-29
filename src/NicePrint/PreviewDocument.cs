using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace NicePrint;

internal sealed class PreviewDocument
{
    private readonly PdfDocument? pdf;
    private readonly StorageFile file;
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
        return new PreviewDocument(file, pdf);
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
