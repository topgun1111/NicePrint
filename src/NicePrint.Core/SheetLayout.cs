using System.Drawing;

namespace NicePrint.Core;

public enum LayoutMode { Bypass, One, Two, TwoAcross, TwoStacked, Four, Eight, Booklet, Custom, TwoPlusOne, OnePlusTwo }
public enum SheetOrientation { Auto, Portrait, Landscape }

public sealed record PageGrid
{
    public int Columns { get; }
    public int Rows { get; }
    public int Capacity => Columns * Rows;

    public PageGrid(int columns, int rows)
    {
        if (columns is < 1 or > 4 || rows is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(columns), "Choose between 1 and 4 columns and rows.");
        Columns = columns;
        Rows = rows;
    }
}

public sealed record LayoutOptions(
    LayoutMode Mode, SheetOrientation Orientation, bool Duplex,
    float Gutter, float Binding, bool Borders, bool Enlarge,
    bool Grayscale, bool Lighten, bool PageTags, PageGrid? FrontGrid = null, PageGrid? BackGrid = null)
{
    public bool IsBooklet => Mode == LayoutMode.Booklet;
    public bool IsBypass => Mode == LayoutMode.Bypass;
    public bool IsCustom => Mode == LayoutMode.Custom;
    public bool IsAsymmetricPreset => Mode is LayoutMode.TwoPlusOne or LayoutMode.OnePlusTwo;
    public bool UsesDuplex => Duplex || IsAsymmetricPreset || IsBooklet;
    public bool HasAsymmetricSides => IsAsymmetricPreset || (IsCustom && UsesDuplex);
    public int BackCapacity => Mode switch { LayoutMode.TwoPlusOne => 1, LayoutMode.OnePlusTwo => 2, _ => Back.Capacity };
    public PageGrid Front => FrontGrid ?? new PageGrid(2, 1);
    public PageGrid Back => BackGrid ?? new PageGrid(1, 1);

    public int PagesPerSide => Mode switch
    {
        LayoutMode.Two or LayoutMode.TwoAcross or LayoutMode.TwoStacked or LayoutMode.Booklet => 2,
        LayoutMode.Four => 4,
        LayoutMode.Custom => Front.Capacity,
        LayoutMode.TwoPlusOne => 2,
        LayoutMode.OnePlusTwo => 1,
        LayoutMode.Eight => 8,
        _ => 1
    };
}

public readonly record struct PageSlot(int PageIndex, RectangleF Bounds);

public sealed class SheetLayout(int pageCount, LayoutOptions options)
{
    public int SideCount { get; } = CountSides(pageCount, options);

    private static int CountSides(int pages, LayoutOptions layout)
    {
        if (layout.IsBooklet)
            return checked((int)(((long)pages + 3) / 4 * 2));
        int front = layout.PagesPerSide;
        if (!layout.HasAsymmetricSides)
            return checked((int)(((long)pages + front - 1) / front));
        int pagesPerSheet = front + layout.BackCapacity;
        int remainder = pages % pagesPerSheet;
        return pages / pagesPerSheet * 2 + (remainder > front ? 2 : remainder > 0 ? 1 : 0);
    }

    public int SheetCount => options.UsesDuplex ? SideCount / 2 + SideCount % 2 : SideCount;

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

        int front = options.PagesPerSide;
        int back = options.BackCapacity;
        bool backSide = side % 2 != 0;
        bool asymmetric = options.HasAsymmetricSides;
        int first = asymmetric ? side / 2 * (front + back) + (backSide ? front : 0) : side * front;
        int capacity = asymmetric && backSide ? back : front;
        return Enumerable.Range(first, Math.Min(pageCount - first, capacity)).ToArray();
    }

    public int SideForPage(int page)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(page, pageCount);
        if (options.IsBooklet)
            return (int)Math.Min(page, (long)SideCount * 2 - 1 - page);
        int front = options.PagesPerSide;
        if (!options.HasAsymmetricSides)
            return page / front;
        int pagesPerSheet = front + options.BackCapacity;
        return page / pagesPerSheet * 2 + (page % pagesPerSheet >= front ? 1 : 0);
    }

    public int OrientationSide(int side) => options.UsesDuplex ? side & ~1 : side;

    public bool IsLandscape(SizeF firstPage)
    {
        if (options.IsBooklet)
            return true;

        return (options.IsBypass ? SheetOrientation.Auto : options.Orientation) switch
        {
            SheetOrientation.Portrait => false,
            SheetOrientation.Landscape => true,
            _ when options.Mode == LayoutMode.TwoAcross => true,
            _ when options.Mode == LayoutMode.TwoStacked => false,
            _ when options.IsAsymmetricPreset => firstPage.Height >= firstPage.Width,
            _ when options.IsCustom => firstPage.Width * options.Front.Columns > firstPage.Height * options.Front.Rows,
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
            bool back = options.UsesDuplex && side % 2 != 0;
            area = new RectangleF(area.X + (back ? 0 : binding), area.Y, area.Width - binding, area.Height);
        }

        var grid = options.IsCustom && options.UsesDuplex && side % 2 != 0 ? options.Back : options.Front;
        (int columns, int rows) = options.IsCustom ? (grid.Columns, grid.Rows) : options.Mode switch
        {
            LayoutMode.TwoPlusOne or LayoutMode.OnePlusTwo =>
                (side % 2 == 0 ? options.PagesPerSide : options.BackCapacity) == 1 ? (1, 1) : landscape ? (2, 1) : (1, 2),
            LayoutMode.TwoAcross => (2, 1),
            LayoutMode.TwoStacked => (1, 2),
            LayoutMode.Two or LayoutMode.Booklet => landscape ? (2, 1) : (1, 2),
            LayoutMode.Four => (2, 2),
            LayoutMode.Eight => landscape ? (4, 2) : (2, 4),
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
