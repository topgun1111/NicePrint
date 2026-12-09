using System.Drawing;

namespace NicePrint.Core;

public sealed record WorkspacePage<T>(T Source, string JobName, int SourceIndex, string Note = "", RectangleF? Placement = null, int QuarterTurns = 0);

public sealed class PageWorkspace<T>
{
    private readonly List<WorkspacePage<T>> pages = [];

    public int Count => pages.Count;
    public WorkspacePage<T> this[int index] => pages[index];

    public void Add(T source, string jobName, int pageCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageCount);
        for (int index = 0; index < pageCount; index++)
            pages.Add(new WorkspacePage<T>(source, jobName, index));
    }

    public void Move(int from, int to)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(to);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(to, pages.Count);
        var item = pages[from];
        pages.RemoveAt(from);
        pages.Insert(to, item);
    }

    public void Swap(int first, int second) => (pages[first], pages[second]) = (pages[second], pages[first]);

    public void Replace(IEnumerable<WorkspacePage<T>> replacement)
    {
        pages.Clear();
        pages.AddRange(replacement);
    }

    public WorkspacePage<T> Remove(int index)
    {
        var item = pages[index];
        pages.RemoveAt(index);
        return item;
    }

    public void Restore(int index, WorkspacePage<T> page) => pages.Insert(index, page);

    public void SetNote(int index, string note) => pages[index] = pages[index] with { Note = note };

    public void SetPlacement(int index, RectangleF? placement) => pages[index] = pages[index] with { Placement = placement };

    public void Rotate(int index, int direction = 1)
    {
        if (direction is not (-1 or 1))
            throw new ArgumentOutOfRangeException(nameof(direction));
        var page = pages[index];
        pages[index] = page with { QuarterTurns = (page.QuarterTurns + direction + 4) % 4, Placement = null };
    }

    public void Duplicate(int index) => pages.Insert(index + 1, pages[index] with { });
}
