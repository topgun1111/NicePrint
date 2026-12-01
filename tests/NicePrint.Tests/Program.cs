using System.Drawing;
using NicePrint.Core;

int checks = 0;
var printable = new RectangleF(5, 10, 200, 100);
Check(PrintGeometry.Fit(new SizeF(100, 200), printable) == new RectangleF(80, 10, 50, 100), "portrait fit");
Check(PrintGeometry.Fit(new SizeF(400, 100), printable) == new RectangleF(5, 35, 200, 50), "landscape fit");
Check(PrintGeometry.IsNicePrintQueue("niceprint"), "virtual queue exclusion");
Check(PrintGeometry.IsNicePrintQueue("NicePrint (Copy 1)"), "duplicate queue exclusion");
Check(!PrintGeometry.IsNicePrintQueue("Brother DCP-T830DW"), "physical queue allowed");
string updateJson = """
[
 {"draft":false,"tag_name":"v0.1.9-preview-aaaaaaaa","body":"old","assets":[{"id":1,"name":"NicePrint-Setup-0.1.9-preview-aaaaaaaa-x64.exe","size":100},{"id":2,"name":"SHA256SUMS.txt","size":80}]},
 {"draft":false,"tag_name":"v0.1.10-preview-bbbbbbbb","body":"new","assets":[{"id":3,"name":"NicePrint-Setup-0.1.10-preview-bbbbbbbb-x64.exe","size":100},{"id":4,"name":"SHA256SUMS.txt","size":80}]},
 {"draft":true,"tag_name":"v0.1.99-preview-cccccccc","body":"draft","assets":[]},
 {"draft":false,"tag_name":"v0.1.11-preview-dddddddd","body":"incomplete","assets":[]}
]
""";
var newest = UpdateRelease.Latest(updateJson);
Check(newest?.Version == new Version(0, 1, 10, 0) && newest.Notes == "new" && newest.Installer.Id == 3, "updater selects highest complete non-draft numeric version");
string sha256 = new string('a', 64);
Check(UpdateRelease.ExpectedSha256(sha256 + "  installer.exe\n", "installer.exe") == sha256, "updater matches exact installer checksum");
bool invalidChecksum = false;
try { UpdateRelease.ExpectedSha256(sha256 + "  other.exe", "installer.exe"); }
catch (InvalidDataException) { invalidChecksum = true; }
Check(invalidChecksum, "updater rejects unrelated checksum");
Check(PrintGeometry.IsMicrosoftPdfQueue("Microsoft Print to PDF"), "Microsoft PDF destination");
Check(PrintGeometry.IsMicrosoftPdfQueue("microsoft print to pdf (Copy 1)"), "duplicate Microsoft PDF destination");
Check(!PrintGeometry.IsMicrosoftPdfQueue("Brother DCP-T830DW") &&
    !PrintGeometry.IsMicrosoftPdfQueue(null), "physical and missing printers do not request PDF output");
var first = PrintGeometry.SessionFile("../first", ".pdf");
Check(first.Length == 68 && first[..64].All(Uri.IsHexDigit), "safe session path");
Check(first != PrintGeometry.SessionFile("../second", ".pdf"), "isolated jobs");
string inboxRoot = Path.Combine(Path.GetTempPath(), "NicePrint-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(inboxRoot);
try
{
    string input = Path.Combine(inboxRoot, "original.pdf");
    string workspaceFolder = Path.Combine(inboxRoot, "workspace");
    File.WriteAllText(input, "first document");
    CaptureInbox.Publish(inboxRoot, input, "First image");
    File.WriteAllText(input, "second document");
    CaptureInbox.Publish(inboxRoot, input, "Second image");
    File.Delete(input);
    Directory.CreateDirectory(Path.Combine(inboxRoot, "NicePrint-inbox", "partial.staging"));
    var pending = CaptureInbox.Pending(inboxRoot);
    Check(pending.Length == 2, "only complete captured jobs are visible");
    var capturedA = CaptureInbox.Claim(pending[0], workspaceFolder);
    var capturedB = CaptureInbox.Claim(pending[1], workspaceFolder);
    Check(capturedA.Title == "First image" && capturedB.Title == "Second image", "jobs retain titles and arrival order");
    Check(File.ReadAllText(capturedA.PdfPath) == "first document" &&
        File.ReadAllText(capturedB.PdfPath) == "second document", "workspace retains independent copies after spool cleanup");
    Check(CaptureInbox.Pending(inboxRoot).Length == 0, "claimed jobs are not imported again");
    Check(File.ReadAllText(capturedA.PdfPath) == "first document", "captured file can be read repeatedly");
}
finally { Directory.Delete(inboxRoot, true); }
var options = new LayoutOptions(LayoutMode.One, SheetOrientation.Auto, false, 0, 0,
    false, true, false, false, false);
var twoUp = new SheetLayout(5, options with { Mode = LayoutMode.Two, Duplex = true, Gutter = 10, Binding = 10 });
Check(twoUp.SideCount == 3 && twoUp.SheetCount == 2, "duplex sheet count with an odd last side");
Check(twoUp.PageIndexes(2).SequenceEqual(new[] { 4 }), "partial 2-up side");
Check(twoUp.IsLandscape(new SizeF(100, 200)), "2-up places portrait pages side by side by default");
Check(twoUp.OrientationSide(1) == 0 && twoUp.OrientationSide(2) == 2, "paired duplex sides share an orientation");
var front = twoUp.Place(0, printable, true);
var back = twoUp.Place(1, printable, true);
Check(front[0].Bounds == new RectangleF(15, 10, 90, 100) && front[1].Bounds.X == 115, "front binding margin and gutter");
Check(back[0].Bounds.X == 5 && back[1].Bounds.Right == 195, "back binding margin moves to the right");

var booklet = new SheetLayout(5, options with { Mode = LayoutMode.Booklet, Duplex = true, Binding = 5 });
Check(booklet.SideCount == 4 && booklet.SheetCount == 2, "booklet padding to a multiple of four");
Check(booklet.PageIndexes(0).SequenceEqual(new[] { -1, 0 }), "booklet outer front");
Check(booklet.PageIndexes(1).SequenceEqual(new[] { 1, -1 }), "booklet outer back");
Check(booklet.PageIndexes(2).SequenceEqual(new[] { -1, 2 }), "booklet inner front");
Check(booklet.PageIndexes(3).SequenceEqual(new[] { 3, 4 }), "booklet inner back");
Check(booklet.IsLandscape(new SizeF(100, 200)) && booklet.Place(0, printable, true)[1].Bounds.X == 110,
    "booklet landscape and center binding allowance");

var fourUp = new SheetLayout(4, options with { Mode = LayoutMode.Four });
Check(fourUp.Place(0, printable, false)[3].Bounds == new RectangleF(105, 60, 100, 50), "4-up row order");
var eightUp = new SheetLayout(9, options with { Mode = LayoutMode.Eight });
Check(eightUp.Place(0, printable, true)[7].Bounds == new RectangleF(155, 60, 50, 50), "8-up landscape grid");
Check(eightUp.Place(0, printable, false)[7].Bounds == new RectangleF(105, 85, 100, 25), "8-up portrait grid");

var bypass = new SheetLayout(1, options with { Mode = LayoutMode.Bypass, Gutter = 30, Binding = 80,
    Orientation = SheetOrientation.Landscape });
Check(bypass.Place(0, printable, false)[0].Bounds == printable &&
    !bypass.IsLandscape(new SizeF(100, 200)), "bypass ignores layout adjustments");
Check(PrintGeometry.Fit(new SizeF(30, 20), printable, enlarge: false) == new RectangleF(90, 50, 30, 20),
    "original size is preserved when enlargement is off");
try
{
    twoUp.Place(0, new RectangleF(0, 0, 10, 10), true);
    throw new InvalidOperationException("Expected the tiny paper to reject the margins.");
}
catch (InvalidOperationException error) when (error.Message.StartsWith("The gutter"))
{
    checks++;
}
var across = new SheetLayout(5, options with { Mode = LayoutMode.TwoAcross, Duplex = true });
var vertical = new SheetLayout(5, options with { Mode = LayoutMode.TwoStacked, Duplex = true });
Check(across.IsLandscape(new SizeF(200, 100)), "side-by-side preset defaults to landscape");
Check(!vertical.IsLandscape(new SizeF(100, 200)), "stacked preset defaults to portrait");
Check(across.Place(0, printable, false)[1].Bounds == new RectangleF(105, 10, 100, 100),
    "side-by-side preset keeps columns on portrait paper");
Check(vertical.Place(1, printable, true)[1].Bounds == new RectangleF(5, 60, 200, 50),
    "stacked preset keeps rows on the landscape back");
Check(across.SideCount == 3 && vertical.SideCount == 3 && across.PageIndexes(2).SequenceEqual(new[] { 4 }),
    "both presets accept an odd final page");
Check(!new SheetLayout(2, options with { Mode = LayoutMode.TwoAcross, Orientation = SheetOrientation.Portrait })
    .IsLandscape(new SizeF(100, 200)), "explicit orientation overrides the preset default");

var custom = options with { Mode = LayoutMode.Custom, Duplex = true,
    FrontGrid = new PageGrid(2, 1), BackGrid = new PageGrid(1, 1) };
var twoFrontOneBack = new SheetLayout(8, custom);
Check(twoFrontOneBack.SideCount == 5 && twoFrontOneBack.SheetCount == 3,
    "front two, back one, with the final back left blank");
Check(twoFrontOneBack.PageIndexes(0).SequenceEqual(new[] { 0, 1 }) &&
    twoFrontOneBack.PageIndexes(1).SequenceEqual(new[] { 2 }) &&
    twoFrontOneBack.PageIndexes(4).SequenceEqual(new[] { 6, 7 }), "asymmetric job keeps reading order");
var oneFrontTwoBack = new SheetLayout(5, custom with { FrontGrid = new PageGrid(1, 1), BackGrid = new PageGrid(1, 2) });
Check(oneFrontTwoBack.PageIndexes(1).SequenceEqual(new[] { 1, 2 }) &&
    oneFrontTwoBack.PageIndexes(3).SequenceEqual(new[] { 4 }), "partial back side and one-up front");
Check(twoFrontOneBack.Place(0, printable, false)[1].Bounds.X == 105, "2 × 1 remains horizontal on portrait paper");
var stacked = new SheetLayout(4, custom with { BackGrid = new PageGrid(1, 2) });
Check(stacked.Place(1, printable, true)[1].Bounds.Y == 60, "1 × 2 remains vertical on landscape paper");
var simplex = new SheetLayout(5, custom with { Duplex = false });
Check(simplex.SideCount == 3 && simplex.SheetCount == 3 && simplex.PageIndexes(1).SequenceEqual(new[] { 2, 3 }),
    "custom simplex always uses the front grid");
foreach (var sample in new[] { twoFrontOneBack, oneFrontTwoBack, stacked, simplex, booklet, eightUp })
{
    Check(Enumerable.Range(0, sample.SideCount).All(side => sample.PageIndexes(side)
        .Where(index => index >= 0).All(index => sample.SideForPage(index) == side)),
        "page selection finds the correct printed side");
}

var workspace = new PageWorkspace<string>();
workspace.Add("first", "Worksheet.pdf", 2);
workspace.Add("second", "Answer key.pdf", 1);
Check(workspace.Count == 3 && workspace[2].SourceIndex == 0, "combining jobs retains original source page numbers");
workspace.SetNote(2, "Teacher copy");
workspace.Move(2, 0);
Check(workspace[0].Source == "second" && workspace[0].Note == "Teacher copy", "notes follow reordered pages");
var removed = workspace.Remove(0);
Check(workspace.Count == 2 && workspace[0].Source == "first", "deleting leaves the remaining job in order");
workspace.Restore(0, removed);
Check(workspace.Count == 3 && workspace[0].Note == "Teacher copy", "undo restores the source and its note");
var landscapeA4 = new SizeF(1169, 827);
var reversedDriverArea = new RectangleF(18, 15, 792, 1137);
var correctedPrintable = PrintGeometry.PrintableOnSheet(landscapeA4, reversedDriverArea);
Check(correctedPrintable == new RectangleF(15, 18, 1137, 792), "landscape driver metrics map to the whole sheet");
var centered = new SheetLayout(2, options with { Mode = LayoutMode.TwoAcross }).Place(0, correctedPrintable, true);
Check(centered[0].Bounds.X == 15 && centered[1].Bounds.Right == 1152 &&
    centered[0].Bounds.Width == centered[1].Bounds.Width, "2 across fills both usable halves");
Check(PrintGeometry.PrintableOnSheet(landscapeA4, correctedPrintable) == correctedPrintable,
    "properly oriented landscape coordinates stay intact");
var portraitA4 = new SizeF(827, 1169);
Check(PrintGeometry.PrintableOnSheet(portraitA4, reversedDriverArea) == reversedDriverArea,
    "properly oriented portrait coordinates stay intact");
var narrowRegion = new RectangleF(20, 20, 250, 750);
Check(PrintGeometry.PrintableOnSheet(landscapeA4, narrowRegion) == narrowRegion,
    "a narrow but valid printable region is preserved");

var manualSlot = new RectangleF(10, 20, 100, 200);
var fittedPage = new RectangleF(35, 20, 50, 200);
var normalized = PagePlacement.Normalize(fittedPage, manualSlot);
Check(normalized == new RectangleF(.25f, 0, .5f, 1), "normalize the fitted page inside its slot");
Check(PagePlacement.Resolve(PagePlacement.Full, manualSlot) == manualSlot, "fill stretches to every usable edge");
Check(PagePlacement.Resolve(normalized, manualSlot) == fittedPage, "manual rectangle round trip");
var stretched = PagePlacement.Drag(normalized, -.25f, 0, ResizeEdges.Left);
stretched = PagePlacement.Drag(stretched, .25f, 0, ResizeEdges.Right);
Check(stretched == PagePlacement.Full, "independent left and right resizing fills the slot");
var movable = new RectangleF(.25f, .25f, .5f, .5f);
Check(PagePlacement.Drag(movable, 5, -5, ResizeEdges.Move) == new RectangleF(.5f, 0, .5f, .5f),
    "dragging cannot cross the printable slot");
Check(PagePlacement.Drag(movable, 5, 5, ResizeEdges.Right | ResizeEdges.Bottom) ==
    new RectangleF(.25f, .25f, .75f, .75f), "corner resizing is clamped");
Check(PagePlacement.Drag(movable, -5, -5, ResizeEdges.Right | ResizeEdges.Bottom).Width >= .019f,
    "dragging past the opposite edge cannot invert a page");
foreach (var slot in centered)
    Check(PagePlacement.Resolve(PagePlacement.Full, slot.Bounds) == slot.Bounds, "both landscape halves can fill independently");
var stackedSlots = vertical.Place(0, printable, false);
foreach (var slot in stackedSlots)
    Check(PagePlacement.Resolve(PagePlacement.Full, slot.Bounds) == slot.Bounds, "both stacked halves can fill independently");
workspace.SetPlacement(0, movable);
workspace.Move(0, 1);
Check(workspace[1].Placement == movable, "manual sizing follows reordered pages");
workspace.SetNote(1, "Updated note");
Check(workspace[1].Placement == movable, "editing a note preserves sizing");
var sized = workspace.Remove(1);
workspace.Restore(1, sized);
Check(workspace[1].Placement == movable, "undo removal restores sizing");
workspace.SetPlacement(1, null);
Check(workspace[1].Placement is null, "reset restores automatic sizing");

var wheelNav = new SideWheelNavigator();
var duplexWheelLayout = new SheetLayout(8, options with { Mode = LayoutMode.TwoAcross, Duplex = true });
int wheelSide = wheelNav.Advance(0, duplexWheelLayout.SideCount, -120);
Check(wheelSide == 1 && duplexWheelLayout.PageIndexes(wheelSide).SequenceEqual(new[] { 2, 3 }),
    "wheel down moves from the front pair to the back pair");
Check(wheelNav.Advance(wheelSide, duplexWheelLayout.SideCount, 120) == 0, "wheel up returns to the front");
Check(wheelNav.Advance(0, 4, -60) == 0 && wheelNav.Advance(0, 4, -60) == 1, "high resolution wheel accumulates");
Check(wheelNav.Advance(1, 4, -240) == 3, "multiple notches navigate multiple sides");
Check(wheelNav.Advance(3, 4, -120) == 3 && wheelNav.Advance(0, 4, 120) == 0, "wheel clamps at both ends");
Check(wheelNav.Advance(1, 4, -60) == 1 && wheelNav.Advance(1, 4, 120) == 0, "wheel reversal does not require extra movement");

workspace.SetPlacement(1, PagePlacement.Full);
workspace.Rotate(1);
Check(workspace[1].QuarterTurns == 1 && workspace[1].Placement is null, "rotation resets manual rectangle");
workspace.Duplicate(1);
Check(workspace[2].QuarterTurns == 1 && workspace[2].SourceIndex == workspace[1].SourceIndex, "duplicate retains rotation and source");
for (int turn = 0; turn < 3; turn++) workspace.Rotate(1);
Check(workspace[1].QuarterTurns == 0 && workspace[2].QuarterTurns == 1, "rotation wraps independently");

foreach (var preset in new[] { LayoutMode.TwoPlusOne, LayoutMode.OnePlusTwo })
{
    int firstCapacity = preset == LayoutMode.TwoPlusOne ? 2 : 1;
    for (int count = 1; count <= 12; count++)
    {
        var asymmetric = new SheetLayout(count, options with { Mode = preset, Duplex = false });
        Check(asymmetric.SheetCount == (count + 2) / 3, "asymmetric preset requires duplex");
        Check(Enumerable.Range(0, asymmetric.SideCount).SelectMany(asymmetric.PageIndexes)
            .SequenceEqual(Enumerable.Range(0, count)), "asymmetric preset preserves page sequence");
        for (int side = 0; side < asymmetric.SideCount; side++)
        {
            int capacity = side % 2 == 0 ? firstCapacity : 3 - firstCapacity;
            Check(asymmetric.PageIndexes(side).Length <= capacity, "preset side capacity");
            foreach (int index in asymmetric.PageIndexes(side))
                Check(asymmetric.SideForPage(index) == side, "preset reverse page lookup");
            foreach (bool landscape in new[] { true, false })
            {
                var slots = asymmetric.Place(side, printable, landscape);
                Check(slots[0].Bounds.Width == (capacity == 2 && landscape ? printable.Width / 2 : printable.Width)
                    && slots[0].Bounds.Height == (capacity == 2 && !landscape ? printable.Height / 2 : printable.Height),
                    "preset geometry follows paper orientation");
            }
        }
    }
}

int otherPageTurns = workspace[2].QuarterTurns;
workspace.Rotate(1, -1);
Check(workspace[1].QuarterTurns == 3, "left rotation wraps to 270 degrees");
Check(workspace[2].QuarterTurns == otherPageTurns, "left rotation does not affect adjacent pages");
workspace.Rotate(1, 1);
Check(workspace[1].QuarterTurns == 0, "right rotation reverses left rotation");
var portraitPair = new SheetLayout(2, options with { Mode = LayoutMode.Two, Orientation = SheetOrientation.Portrait });
var landscapePair = new SheetLayout(2, options with { Mode = LayoutMode.Two, Orientation = SheetOrientation.Landscape });
Check(!portraitPair.IsLandscape(new SizeF(100, 200)) && landscapePair.IsLandscape(new SizeF(100, 200)),
    "whole sheet orientation is independent of individual page turns");
Check(portraitPair.PageIndexes(0).SequenceEqual(landscapePair.PageIndexes(0)), "sheet rotation preserves source order");

RectangleF FitPaper(bool landscape) => landscape ? new RectangleF(0, 0, 1169, 827) : new RectangleF(0, 0, 827, 1169);
var smartPair = new SheetLayout(2, options with { Mode = LayoutMode.Two });
var tall = new SizeF(827, 1169);
var wide = new SizeF(1169, 827);
var tallPlan = smartPair.BestFit(0, _ => tall, FitPaper);
var widePlan = smartPair.BestFit(0, _ => wide, FitPaper);
Check(tallPlan.Landscape && smartPair.Place(0, FitPaper(true), true, tallPlan.FrontGrid)[1].Bounds.X > 0,
    "best fit puts two portrait pages side by side on landscape paper");
Check(!widePlan.Landscape && smartPair.Place(0, FitPaper(false), false, widePlan.FrontGrid)[1].Bounds.Y > 0,
    "best fit stacks two landscape pages on portrait paper");
var mixA = smartPair.BestFit(0, i => i == 0 ? tall : wide, FitPaper);
var mixB = smartPair.BestFit(0, i => i == 0 ? wide : tall, FitPaper);
Check(mixA == mixB, "mixed orientation fit is independent of input order");
var smartDuplex = new SheetLayout(4, options with { Mode = LayoutMode.Two, Duplex = true });
var duplexPlan = smartDuplex.BestFit(0, i => i < 2 ? tall : wide, FitPaper);
Check(duplexPlan == smartDuplex.BestFit(1, i => i < 2 ? tall : wide, FitPaper),
    "front and back resolve the same sheet plan");
var backDominates = new SheetLayout(4, options with { Mode = LayoutMode.Two, Duplex = true });
Check(backDominates.BestFit(0, i => i == 0 ? tall : wide, FitPaper).Landscape == false,
    "the back and second front page influence the orientation");
var asymmetricSmart = new SheetLayout(3, options with { Mode = LayoutMode.OnePlusTwo });
Check(asymmetricSmart.BestFit(0, i => i == 0 ? tall : wide, FitPaper) ==
    asymmetricSmart.BestFit(1, i => i == 0 ? tall : wide, FitPaper), "1+2 evaluates both sides");
Check(!portraitPair.BestFit(0, _ => tall, FitPaper).Landscape, "explicit paper orientation wins");
Check(across.BestFit(0, _ => wide, FitPaper).Landscape, "fixed across preset wins");
foreach (var (mode, count) in new[] { (LayoutMode.Four, 4), (LayoutMode.Eight, 8) })
{
    var smart = new SheetLayout(count, options with { Mode = mode });
    var plan = smart.BestFit(0, _ => wide, FitPaper);
    var slots = smart.Place(0, FitPaper(plan.Landscape), plan.Landscape, plan.FrontGrid);
    Check(slots.Select(s => s.PageIndex).SequenceEqual(Enumerable.Range(0, count)), "smart grid preserves page order");
    Check(slots.All(s => FitPaper(plan.Landscape).Contains(s.Bounds)), "smart grid remains printable");
}

Console.WriteLine($"Passed {checks} NicePrint checks.");

void Check(bool condition, string name)
{
    if (!condition)
        throw new InvalidOperationException($"Failed: {name}");
    checks++;
}
