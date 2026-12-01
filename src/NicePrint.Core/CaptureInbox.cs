namespace NicePrint.Core;

public sealed record CapturedJob(string PdfPath, string Title);

public static class CaptureInbox
{
    private static string Inbox(string root) => Path.Combine(root, "NicePrint-inbox");

    // Publish a complete directory atomically; the consumer never sees a partial PDF.
    public static void Publish(string root, string sourcePdf, string? title)
    {
        string inbox = Inbox(root);
        Directory.CreateDirectory(inbox);
        string id = DateTime.UtcNow.Ticks.ToString("D19", System.Globalization.CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N");
        string staging = Path.Combine(inbox, id + ".staging");
        Directory.CreateDirectory(staging);
        try
        {
            File.Copy(sourcePdf, Path.Combine(staging, "document.pdf"));
            File.WriteAllText(Path.Combine(staging, "title.txt"), title ?? "");
            Directory.Move(staging, Path.Combine(inbox, id + ".ready"));
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    public static string[] Pending(string root)
    {
        string inbox = Inbox(root);
        return Directory.Exists(inbox)
            ? Directory.GetDirectories(inbox, "*.ready").OrderBy(path => path, StringComparer.Ordinal).ToArray()
            : [];
    }

    // Move into the active workspace, so subsequent scans cannot import it twice.
    // Keep the PDF independent of the spooler's original file for repeated printing.
    public static CapturedJob Claim(string pending, string workspaceFolder)
    {
        Directory.CreateDirectory(workspaceFolder);
        string destination = Path.Combine(workspaceFolder, Path.GetFileName(pending));
        Directory.Move(pending, destination);
        return new CapturedJob(Path.Combine(destination, "document.pdf"),
            File.ReadAllText(Path.Combine(destination, "title.txt")));
    }
}
