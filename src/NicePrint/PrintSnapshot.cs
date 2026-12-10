using System.Drawing;
using System.IO.Compression;
using System.Text.Json;
using NicePrint.Core;
using Windows.Storage;

namespace NicePrint;

internal sealed record SnapshotPlacement(float X, float Y, float Width, float Height)
{
    public RectangleF ToRectangle() => new(X, Y, Width, Height);
}

internal sealed record SnapshotPage(int Asset, string JobName, int SourceIndex, string Note,
    SnapshotPlacement? Placement, int QuarterTurns);

internal sealed record SnapshotSettings(LayoutOptions Layout, string? Printer, short Copies, int Sides,
    PaperChoice? Paper, TrayChoice? Tray);

internal sealed record SnapshotManifest(int Version, SnapshotSettings Settings, string[] Extensions, SnapshotPage[] Pages);

internal static class PrintSnapshot
{
    public const string Extension = ".niceprint";
    private const int Version = 1;
    internal const string ThumbnailName = "thumbnail.bmp";
    private const string ManifestName = "job.json";

    public static string Folder
    {
        get
        {
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(documents))
                throw new IOException("Windows Documents is unavailable.");
            return Path.Combine(documents, "NicePrint");
        }
    }

    public static string Save(string folder, PageWorkspace<PreviewDocument> workspace, SnapshotSettings settings,
        byte[]? thumbnail)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"Print-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}-{Guid.NewGuid():N}{Extension}");
        string pending = path + ".tmp";
        var files = new List<string>();
        var assetIndexes = new Dictionary<PreviewDocument, int>();
        var pages = new SnapshotPage[workspace.Count];
        for (int i = 0; i < pages.Length; i++)
        {
            var page = workspace[i];
            if (!assetIndexes.TryGetValue(page.Source, out int asset))
            {
                asset = files.Count;
                assetIndexes.Add(page.Source, asset);
                files.Add(page.Source.LocalPath);
            }

            var placement = page.Placement is { } rect
                ? new SnapshotPlacement(rect.X, rect.Y, rect.Width, rect.Height) : null;
            pages[i] = new SnapshotPage(asset, page.JobName, page.SourceIndex, page.Note, placement, page.QuarterTurns);
        }

        var extensions = files.Select(file => Path.GetExtension(file).ToLowerInvariant()).ToArray();
        var manifest = new SnapshotManifest(Version, settings, extensions, pages);
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                if (thumbnail is not null)
                    WriteThumbnail(archive, thumbnail);
                using (var entry = archive.CreateEntry(ManifestName).Open())
                    JsonSerializer.Serialize(entry, manifest);
                for (int i = 0; i < files.Count; i++)
                    archive.CreateEntryFromFile(files[i], AssetName(i, extensions[i]), CompressionLevel.NoCompression);
            }
            File.Move(pending, path);
            return path;
        }
        catch
        {
            try { File.Delete(pending); }
            catch (Exception cleanup) { System.Diagnostics.Trace.TraceWarning("Snapshot cleanup: {0}", cleanup.Message); }
            throw;
        }
    }

    public static void AddThumbnail(string path, Func<byte[]> render)
    {
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var original = new ZipArchive(input, ZipArchiveMode.Read);
            if (original.GetEntry(ThumbnailName) is not null)
                return;
            // Older releases only compressed the job manifest. Avoid expanding unexpected entries.
            if (original.Entries.Any(entry => entry.FullName != ManifestName && entry.CompressedLength != entry.Length))
                return;

            byte[] thumbnail = render();
            using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
            using (var updated = new ZipArchive(output, ZipArchiveMode.Create))
            {
                WriteThumbnail(updated, thumbnail);
                foreach (var entry in original.Entries)
                {
                    var compression = entry.CompressedLength < entry.Length
                        ? CompressionLevel.Optimal : CompressionLevel.NoCompression;
                    var copy = updated.CreateEntry(entry.FullName, compression);
                    copy.LastWriteTime = entry.LastWriteTime;
                    copy.ExternalAttributes = entry.ExternalAttributes;
                    using var source = entry.Open();
                    using var destination = copy.Open();
                    source.CopyTo(destination);
                }
            }
            File.Replace(pending, path, destinationBackupFileName: null);
        }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception cleanup) { System.Diagnostics.Trace.TraceWarning("Snapshot cleanup: {0}", cleanup.Message); }
        }
    }

    private static void WriteThumbnail(ZipArchive archive, byte[] thumbnail)
    {
        // Explorer reads the first stored entry without scanning or decompressing the job.
        using var preview = archive.CreateEntry(ThumbnailName, CompressionLevel.NoCompression).Open();
        preview.Write(thumbnail);
    }

    public static async Task<(SnapshotSettings Settings, WorkspacePage<PreviewDocument>[] Pages, bool HasThumbnail)> LoadAsync(
        StorageFile file, string workspaceFolder)
    {
        using var input = await file.OpenStreamForReadAsync();
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        using var metadata = (archive.GetEntry(ManifestName) ??
            throw new InvalidDataException("This file does not contain a NicePrint job.")).Open();
        var manifest = await JsonSerializer.DeserializeAsync<SnapshotManifest>(metadata);
        if (manifest is not { Version: Version, Settings.Layout: not null, Extensions.Length: > 0, Pages.Length: > 0 } ||
            !Enum.IsDefined(manifest.Settings.Layout.Mode) || !Enum.IsDefined(manifest.Settings.Layout.Orientation) ||
            manifest.Settings.Copies is < 1 or > 99 || manifest.Settings.Sides is < 0 or > 2)
            throw new InvalidDataException("This NicePrint snapshot is damaged or uses an unsupported format.");

        string folder = Path.Combine(workspaceFolder, "snapshot-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var documents = new PreviewDocument[manifest.Extensions.Length];
            for (int i = 0; i < documents.Length; i++)
            {
                string extension = manifest.Extensions[i];
                if (extension is not (".pdf" or ".png" or ".jpg" or ".jpeg" or ".bmp"))
                    throw new InvalidDataException("The snapshot contains an unsupported source format.");
                string name = AssetName(i, extension);
                var asset = archive.GetEntry(name) ?? throw new InvalidDataException("The snapshot is missing a source file.");
                // Only extract known asset names into the private workspace, never paths from the archive.
                string path = Path.Combine(folder, name);
                using (var content = asset.Open())
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    await content.CopyToAsync(output);
                documents[i] = await PreviewDocument.OpenAsync(await StorageFile.GetFileFromPathAsync(path));
            }

            var pages = manifest.Pages.Select(page =>
            {
                if (page is null || page.Asset < 0 || page.Asset >= documents.Length ||
                    page.JobName is null || page.Note is null || page.Note.Length > 120 ||
                    page.SourceIndex < 0 || page.SourceIndex >= documents[page.Asset].Count ||
                    page.QuarterTurns is < 0 or > 3)
                    throw new InvalidDataException("The snapshot contains invalid page information.");
                var placement = page.Placement?.ToRectangle();
                if (placement.HasValue)
                    PagePlacement.Resolve(placement.Value, PagePlacement.Full);
                return new WorkspacePage<PreviewDocument>(documents[page.Asset], page.JobName,
                    page.SourceIndex, page.Note, placement, page.QuarterTurns);
            }).ToArray();
            return (manifest.Settings, pages, archive.GetEntry(ThumbnailName) is not null);
        }
        catch
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception cleanup) { System.Diagnostics.Trace.TraceWarning("Snapshot cleanup: {0}", cleanup.Message); }
            throw;
        }
    }

    private static string AssetName(int index, string extension) => $"source-{index}{extension}";
}
