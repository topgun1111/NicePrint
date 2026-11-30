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
