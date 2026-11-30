using System.Drawing;

namespace NicePrint.Core;

[Flags]
public enum ResizeEdges { Move = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

/// <summary>A manual page rectangle expressed as fractions of its available slot.</summary>
public static class PagePlacement
{
    public static RectangleF Full => new(0, 0, 1, 1);

    public static RectangleF Normalize(RectangleF target, RectangleF slot)
    {
        if (slot.Width <= 0 || slot.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(slot));
        return RectangleF.FromLTRB(
            Math.Clamp((target.Left - slot.Left) / slot.Width, 0, 1),
            Math.Clamp((target.Top - slot.Top) / slot.Height, 0, 1),
            Math.Clamp((target.Right - slot.Left) / slot.Width, 0, 1),
            Math.Clamp((target.Bottom - slot.Top) / slot.Height, 0, 1));
    }

    public static RectangleF Resolve(RectangleF placement, RectangleF slot)
    {
        if (!float.IsFinite(placement.X) || !float.IsFinite(placement.Y) ||
            !float.IsFinite(placement.Width) || !float.IsFinite(placement.Height) ||
            placement.Width <= 0 || placement.Height <= 0 ||
            placement.Left < 0 || placement.Top < 0 || placement.Right > 1.000001f || placement.Bottom > 1.000001f)
            throw new ArgumentOutOfRangeException(nameof(placement));
        return RectangleF.FromLTRB(slot.Left + placement.Left * slot.Width,
            slot.Top + placement.Top * slot.Height,
            slot.Left + Math.Min(placement.Right, 1) * slot.Width,
            slot.Top + Math.Min(placement.Bottom, 1) * slot.Height);
    }

    public static RectangleF Drag(RectangleF start, float dx, float dy, ResizeEdges edges)
    {
        if (!float.IsFinite(dx) || !float.IsFinite(dy))
            return start;
        float l = start.Left, t = start.Top, r = Math.Min(1, start.Right), b = Math.Min(1, start.Bottom);
        if (edges == ResizeEdges.Move)
            return new RectangleF(Math.Clamp(l + dx, 0, Math.Max(0, 1 - start.Width)),
                Math.Clamp(t + dy, 0, Math.Max(0, 1 - start.Height)), start.Width, start.Height);

        // Permit very small automatic fits to expand without jumping on first drag.
        float minWidth = Math.Min(.02f, r - l), minHeight = Math.Min(.02f, b - t);
        if (edges.HasFlag(ResizeEdges.Left)) l = Math.Clamp(l + dx, 0, Math.Max(0, r - minWidth));
        if (edges.HasFlag(ResizeEdges.Right)) r = Math.Clamp(r + dx, Math.Min(1, l + minWidth), 1);
        if (edges.HasFlag(ResizeEdges.Top)) t = Math.Clamp(t + dy, 0, Math.Max(0, b - minHeight));
        if (edges.HasFlag(ResizeEdges.Bottom)) b = Math.Clamp(b + dy, Math.Min(1, t + minHeight), 1);
        return RectangleF.FromLTRB(l, t, r, b);
    }
}
