using System.Drawing;
using System.Security.Cryptography;
using System.Text;

namespace NicePrint.Core;

public static class PrintGeometry
{
    public const string QueueName = "NicePrint";

    public static string SessionFile(string sessionId, string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sessionId))) + extension;
    }

    public static bool IsNicePrintQueue(string name)
    {
        return name.Equals(QueueName, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(QueueName + " (", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(@"\NicePrint", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMicrosoftPdfQueue(string? name) =>
        string.Equals(name, "Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase) ||
        (name?.StartsWith("Microsoft Print to PDF (Copy ", StringComparison.OrdinalIgnoreCase) == true &&
         name.EndsWith(")", StringComparison.Ordinal));

    public static RectangleF PrintableOnSheet(SizeF paper, RectangleF reported)
    {
        var sheet = new RectangleF(PointF.Empty, paper);
        var clipped = RectangleF.Intersect(sheet, reported);
        if (paper.Width == paper.Height || reported.Width == reported.Height ||
            (paper.Width > paper.Height) == (reported.Width > reported.Height))
            return clipped;

        // Some landscape drivers already orient the device coordinates before
        // System.Drawing swaps their axes. Recover only if transposing explains
        // a material loss at the sheet edge and fits the requested paper.
        var swapped = new RectangleF(reported.Y, reported.X, reported.Height, reported.Width);
        const float roundingTolerance = 2;
        if (swapped.Left < -roundingTolerance || swapped.Top < -roundingTolerance ||
            swapped.Right > sheet.Right + roundingTolerance || swapped.Bottom > sheet.Bottom + roundingTolerance)
            return clipped;

        var corrected = RectangleF.Intersect(sheet, swapped);
        return corrected.Width * corrected.Height > clipped.Width * clipped.Height * 1.05f
            ? corrected
            : clipped;
    }

    public static RectangleF Fit(SizeF source, RectangleF target, bool enlarge = true)
    {
        if (source.Width <= 0 || source.Height <= 0 || target.Width <= 0 || target.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(target), "The page dimensions must be positive.");

        float scale = Math.Min(target.Width / source.Width, target.Height / source.Height);
        if (!enlarge)
            scale = Math.Min(scale, 1);
        float width = source.Width * scale;
        float height = source.Height * scale;
        return new RectangleF(target.X + (target.Width - width) / 2,
            target.Y + (target.Height - height) / 2, width, height);
    }
}
