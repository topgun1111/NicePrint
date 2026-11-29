using System.Drawing;
using NicePrint.Core;

var printable = new RectangleF(5, 10, 200, 100);
Check(PrintGeometry.Fit(new SizeF(100, 200), printable) == new RectangleF(80, 10, 50, 100), "portrait fit");
Check(PrintGeometry.Fit(new SizeF(400, 100), printable) == new RectangleF(5, 35, 200, 50), "landscape fit");
Check(PrintGeometry.IsNicePrintQueue("niceprint"), "virtual queue exclusion");
Check(PrintGeometry.IsNicePrintQueue("NicePrint (Copy 1)"), "duplicate queue exclusion");
Check(!PrintGeometry.IsNicePrintQueue("Brother DCP-T830DW"), "physical queue allowed");
var first = PrintGeometry.SessionFile("../first", ".pdf");
Check(first.Length == 68 && first[..64].All(Uri.IsHexDigit), "safe session path");
Check(first != PrintGeometry.SessionFile("../second", ".pdf"), "isolated jobs");
Console.WriteLine("Passed 7 NicePrint checks.");

static void Check(bool condition, string name)
{
    if (!condition)
        throw new InvalidOperationException($"Failed: {name}");
}
