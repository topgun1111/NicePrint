# NicePrint

NicePrint is a Windows 11 virtual printer and preview workspace. The first milestone is a reliable path from another app's Print dialog through NicePrint to a destination printer.

## Current preview

- One x64 software printer called **NicePrint**, registered by the MSIX package on Windows 11 24H2 or later.
- Print-support activation opens the preview even when NicePrint is closed. The capture task converts OpenXPS with the Windows print converter and accepts PDF passthrough. Each preview is tied to its own Windows print session.
- The standalone app opens PDFs, PNGs, JPEGs and BMPs. The preview shows one printable side at a time. Settings include destination, copies, duplex, the printer's supported paper sizes, and portrait, landscape or automatic orientation. NicePrint's own queue is excluded from destination selection.
- Preview and output share the same layout rules. Choose 1, 2, 4 or 8 pages per side, booklet, bypass, or Custom. The **2 up — side by side (2×1)** preset defaults to landscape, and **2 up — stacked (1×2)** defaults to portrait. You can override the paper orientation while keeping the selected arrangement. Custom supports independent front and back grids of 1–4 columns and 1–4 rows. For two pages on the front and one on the back, choose double-sided printing, a 2-column × 1-row front grid and a 1-column × 1-row back grid. A 1-column × 2-row grid stacks two pages vertically. The two sides of a physical sheet share its orientation. Bypass keeps one page per side and fits it to the chosen paper without layout or ink effects. Use borders, page tags, grayscale, or lightening as needed. Turning off enlargement keeps small content at its original size.
- Select an image or PDF page directly on the preview (or in Job pages). Drag its eight handles to stretch width and height independently, or drag the interior to move it within its own printable slot. The outline follows the drag and the page is rerendered on release. Use the toolbar or its menu to fill the selected page, fill this side, or reset the selected page size to proportional automatic sizing. Manual rectangles follow pages during reorder and undo and are relative to their current slot, including changed paper/layout settings. Bypass ignores manual sizing. Hardware margins and reserved note/tag space still apply; stretching may distort content but does not crop it.
- Scroll the mouse wheel over the central preview to navigate printed sides (down for next, up for previous), including duplex front/back and multi-page grids. Ctrl+wheel retains native zoom behavior; the page list and settings keep normal scrolling. The current side indicator remains visible, and the top filename banner and redundant job-count label are removed to leave more preview space. The print job retains its original title internally.
- Booklet pads to a multiple of four logical pages and requires hardware duplex. It uses landscape and short-edge flipping. With automatic orientation, each duplex sheet uses its front-side orientation on both sides.
- With no output printer selected, the preview defaults to A4 and uses estimated printable margins. Once selected, NicePrint uses the print driver's printable area and corrects reversed axes when the reported area would otherwise be clipped at the sheet edge. Output remains raster-based, and Windows manages the physical queue after submission.
- The application runs locally. Captured jobs use package-local temporary storage and are deleted when the workflow finishes normally. Windows manages the temporary folder after interrupted sessions.

## Verification

Run the dependency-free core checks with `dotnet run --project tests/NicePrint.Tests`. The Windows workflow checks the MSIX metadata, signs the package with a preview certificate, and tests deployment through the MSIX and the one-file Setup in a disposable Windows runner before creating a GitHub prerelease.

### Install the preview

On Windows 11 24H2 or newer (x64), download **NicePrint-Setup-…-x64.exe** from the [GitHub prerelease](https://github.com/topgun1111/NicePrint/releases), run it normally and approve the administrator prompt. Setup requires that approval to add the bundled NicePrint preview certificate to **Local Machine → Trusted People** and to install the bundled Microsoft .NET 10 Runtime if needed. NicePrint itself is installed for the Windows account that launched Setup. The Setup executable is unsigned and may appear as an unknown publisher in Windows. Compare its SHA-256 hash with the release's SHA256SUMS.txt before running it.

For upgrades, Setup first tries to install without closing anything. If Windows reports NicePrint is in use, approve the prompt to close NicePrint only and retry, or decline to preserve any unsaved preview edits. No printer service restart or uninstall is needed for the normal update path. Setup writes technical diagnostics to `%TEMP%\NicePrint-Setup.log` instead of displaying raw PowerShell output. Unattended upgrades may explicitly pass `--quiet --close-running` to allow closing the target package.

The MSIX and matching certificate are also included for manual deployment. That path requires the matching certificate in **Local Machine → Trusted People** and the [x64 .NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). To remove NicePrint, use **Settings → Apps → Installed apps**. The preview certificate can be removed from Trusted People after uninstalling.

### Desktop smoke test

1. Confirm **NicePrint** appears in **Settings → Bluetooth & devices → Printers & scanners** and in Edge, Word and FastStone print dialogs.
2. Close NicePrint, then send a two-page job to it. Confirm the preview opens and shows both pages in order.
3. From two applications, send jobs close together. Check that each window shows its own document. Close one window without printing and confirm its job leaves the queue.
4. Select **Brother DCP-T830DW**. Print one A4 job with portrait and landscape pages, then test both duplex flip edges with a numbered two-page document. Confirm page count, scale, placement and duplex physically.
5. Import a PDF and image directly. Print to Microsoft Print to PDF first if installed, then check copies and duplex on the Brother.
6. Check an A4 landscape 2-up sheet and an A4 portrait 4-up sheet against their previews. Print a five-page booklet and confirm its order after folding the two physical sheets. Check grayscale, lightening and borders against the preview.
7. Import a worksheet and answer key together. Move a page across the source boundary, remove and undo a page, and print with a page note. With 8 pages and a 2×1 front / 1×1 back, check the sequence 1–2 / 3, 4–5 / 6, 7–8 / blank. Switch to 1×2 to check vertical placement.
8. On a two-up landscape and stacked portrait sheet, select each page on the preview, drag edge and corner handles, move a smaller page, and use Fill this side. Verify that both pages occupy their respective printable halves without overlap and that reset restores proportional fit. Check a PDF page, an image, zoomed preview, asymmetric duplex and output to Microsoft Print to PDF.
9. On a test machine or VM, verify upgrade and uninstall behavior including removal of the NicePrint queue.

## Job workspace

Use **Add files** to combine PDFs and images in a print workspace, including one opened by the Windows virtual printer. The page list shows source names and thumbnails. Select a page to jump to its printed side. Use **Move up**, **Move down**, and **Remove** to edit the combined order. **Undo removal** restores the most recently removed page until you add or move pages. **Apply note** adds a brief printed footer to that page, and applying an empty note clears it. Bypass leaves out notes and other layout effects. Changes are local to the current workspace.

Future work includes cropping, blank-page detection, reopening saved workspaces, and content-level graphics controls.

Microsoft's [Print Support App sample](https://github.com/microsoft/print-oem-samples) informed the MSIX and Windows print capability definitions. The adapted capabilities file is covered by the included [Microsoft MIT notice](THIRD_PARTY_NOTICES.txt).

## Classic preview workspace
The compact light interface uses a gray icon toolbar, Layout / Jobs / Notes tabs, a centered paper preview and a status bar. Layout radio buttons keep all existing grids and custom duplex settings. The selection tool resizes pages; hand mode disables selection so the zoomed paper can be navigated using the scrollbars or touch. Existing print rendering, page editing and installer behavior are preserved. Toolbar icons have tooltips. This is an independently implemented interface, not a copy of proprietary assets.

The toolbar rotates the paper between portrait and landscape, repeats a selected page, or exports the visible sheet as a preview-resolution PNG. Right-click an image or PDF page on the preview to rotate only that page 90° left or right. This resets that page's manual rectangle, leaves neighboring pages unchanged, and does not change the automatic paper orientation. Both rotation actions affect printed output. Booklet and bypass retain their fixed/automatic orientation rules.

NicePrint opens maximized (normal Windows taskbar remains). The last explicitly selected output printer, layout, duplex edge, orientation and custom grid settings are stored in per-user local package settings and restored on next launch. An unavailable saved printer is not silently replaced. The 2+1 and 1+2 presets put two/one or one/two logical pages on the front/back of each physical sheet, enabling duplex automatically. The paired side uses a horizontal arrangement on landscape paper and a vertical arrangement on portrait paper. Copies are not remembered.

The Layout sidebar no longer contains binding margin, gutter or manual page sizing settings. Extra binding/gutter spacing is always zero; printer hardware margins remain respected. Direct preview dragging and toolbar/menu sizing actions remain available.

The compact sidebar uses 22-DIP radio and checkbox rows and reduced panel gaps. NicePrint uses a custom navy-and-white printer icon with an orange indicator, DPI-qualified package logos and a multi-resolution ICO embedded in the executable and assigned to the preview window. The package verification checks that the window icon is included.

The sidebar radio buttons and checkboxes use dedicated 13-DIP indicator templates with 19-DIP rows and 11-DIP labels; paper and orientation labels are inline. Native controls retain their checked events, keyboard interaction and automation semantics.

Paper source: select a printer to detect its driver-reported paper sources (including additional trays or manual feed when exposed by that driver). The compact Layout sidebar includes a Paper source dropdown beside the paper size controls. Printer default leaves source selection to the driver; a selected source is remembered separately for each printer and used when measuring the preview, validating and submitting every printed side. Refresh printers to re-enumerate sources. A missing saved tray falls back to printer default with a warning; a tray removed after explicit selection is rejected before submission. This reads configured driver capabilities, not paper levels or physical tray occupancy.

Automatic paper orientation now evaluates the fitted area of all original source pages on a physical sheet, including its back in duplex mode, using the selected printer/paper/tray's printable dimensions. Flexible 2-up, 4-up, 8-up, 2+1 and 1+2 arrangements compare alternative regular grids on each side, preserving source order and aspect ratios. Explicit paper orientation, the fixed two-up variants, custom grid dimensions, booklet and bypass remain respected. Individual manual rotation and sizing do not trigger automatic rearrangement of neighbors. The same sheet-planning algorithm is used for preview and print.

Setup creates or refreshes NicePrint.lnk on the installing user's desktop, including redirected desktop folders. The shortcut launches the stable package family through Windows AppsFolder, not a version-specific executable. Its icon is copied to %LOCALAPPDATA%\NicePrint\NicePrint.ico. Shortcut creation failure is logged and does not undo a successful installation. CI checks the shortcut target and icon after clean installation and upgrade. Windows manages the MSIX installation directory (normally under Program Files\WindowsApps); use Get-AppxPackage -Name topgun1111.NicePrint | Select-Object InstallLocation to locate the actual installed package.
