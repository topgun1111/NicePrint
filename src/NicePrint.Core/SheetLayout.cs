using System.Drawing;

namespace NicePrint.Core;

public enum LayoutMode { Bypass, One, Two, Four, Eight, Booklet }
public enum SheetOrientation { Auto, Portrait, Landscape }

public sealed record LayoutOptions(
    LayoutMode Mode, SheetOrientation Orientation, bool Duplex,
    float Gutter, float Binding, bool Borders, bool Enlarge,
    bool Grayscale, bool Lighten, bool PageTags)
{
    public bool IsBooklet => Mode == LayoutMode.Booklet;
    public bool IsBypass => Mode == LayoutMode.Bypass;
    public int PagesPerSide => Mode switch
    {
        LayoutMode.Two or LayoutMode.Booklet => 2,
        LayoutMode.Four => 4,
        LayoutMode.Eight => 8,
        _ => 1
    };
}

public readonly record struct PageSlot(int PageIndex, RectangleF Bounds);

public sealed class SheetLayout(int pageCount, LayoutOptions options)
{
    public int SideCount { get; } = options.IsBooklet
        ? checked((int)(((long)pageCount + 3) / 4 * 2))
        : checked((int)(((long)pageCount + options.PagesPerSide - 1) / options.PagesPerSide));

    public int SheetCount => options.Duplex ? SideCount / 2 + SideCount % 2 : SideCount;

    // Negative indexes indicate the blank positions needed to complete a booklet.
    public int[] PageIndexes(int side)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(side);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(side, SideCount);
        if (options.IsBooklet)
        {
            long paddedCount = (long)SideCount * 2;
            long left = side % 2 == 0 ? paddedCount - side - 1 : side;
            long right = side % 2 == 0 ? side : paddedCount - side - 1;
            return [left < pageCount ? (int)left : -1, right < pageCount ? (int)right : -1];
        }

        int first = side * options.PagesPerSide;
        return Enumerable.Range(first, Math.Min(pageCount - first, options.PagesPerSide)).ToArray();
    }

    public int OrientationSide(int side) => options.Duplex ? side & ~1 : side;

    public bool IsLandscape(SizeF firstPage)
    {
        if (options.IsBooklet)
            return true;

        return (options.IsBypass ? SheetOrientation.Auto : options.Orientation) switch
        {
            SheetOrientation.Portrait => false,
            SheetOrientation.Landscape => true,
            _ => options.PagesPerSide is 2 or 8
                ? firstPage.Height >= firstPage.Width
                : firstPage.Width > firstPage.Height
        };
    }

    public PageSlot[] Place(int side, RectangleF area, bool landscape)
    {
        int[] indexes = PageIndexes(side);
        float gutter = options.IsBypass ? 0 : options.Gutter;
        float binding = options.IsBypass ? 0 : options.Binding;
        if (options.IsBooklet)
            gutter += 2 * binding;
        else
        {
            bool back = options.Duplex && side % 2 != 0;
            area = new RectangleF(area.X + (back ? 0 : binding), area.Y, area.Width - binding, area.Height);
        }

        (int columns, int rows) = options.PagesPerSide switch
        {
            2 => landscape ? (2, 1) : (1, 2),
            4 => (2, 2),
            8 => landscape ? (4, 2) : (2, 4),
            _ => (1, 1)
        };
        float width = (area.Width - (columns - 1) * gutter) / columns;
        float height = (area.Height - (rows - 1) * gutter) / rows;
        if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0)
            throw new InvalidOperationException("The gutter or binding margin is too large for this paper size.");

        var slots = new PageSlot[indexes.Length];
        for (int index = 0; index < slots.Length; index++)
        {
            float x = area.X + index % columns * (width + gutter);
            float y = area.Y + index / columns * (height + gutter);
            slots[index] = new PageSlot(indexes[index], new RectangleF(x, y, width, height));
        }
        return slots;
    }

    public static float Millimeters(float value) => value * 100 / 25.4f;
}
