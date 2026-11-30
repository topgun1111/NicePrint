namespace NicePrint.Core;

/// <summary>Converts wheel deltas to printed-side navigation, including high-resolution wheels.</summary>
public sealed class SideWheelNavigator
{
    private int remainder;

    public void Reset() => remainder = 0;

    public int Advance(int current, int sideCount, int delta)
    {
        if (sideCount <= 0) { Reset(); return current; }
        // Do not make a reversal fight a partially accumulated gesture.
        if (Math.Sign(remainder) != Math.Sign(delta)) remainder = 0;
        long total = (long)remainder + delta;
        long steps = total / 120;
        remainder = (int)(total % 120);
        int result = (int)Math.Clamp(current - steps, 0L, sideCount - 1L);
        if ((result == 0 && total > 0) || (result == sideCount - 1 && total < 0))
            Reset();
        return result;
    }
}
