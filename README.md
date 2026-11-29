# NicePrint

NicePrint is a Windows 11 virtual printer and preview workspace. The first milestone is a reliable path from another app's Print dialog through NicePrint to a destination printer.

## First milestone

- One x64 software printer called **NicePrint**, registered by the MSIX package on Windows 11 24H2 or later.
- Print-support activation opens the preview even when NicePrint is closed. The capture task converts OpenXPS with the Windows print converter and accepts PDF passthrough. Each preview is tied to its own Windows print session.
- The standalone app opens PDFs, PNGs, JPEGs and BMPs. The preview shows one page at a time with page navigation. Print settings include a destination, copies and simplex or duplex. NicePrint's own queue is excluded from destination selection.
- Destination submission renders one page at a time and fits it to the printer's printable area using the destination's configured paper size. Windows manages the physical queue after submission. The first preview uses raster output.
- The application runs locally. Captured jobs use package-local temporary storage and are deleted when the workflow finishes normally. Windows manages the temporary folder after interrupted sessions.

## Verification

Run the dependency-free core checks with `dotnet run --project tests/NicePrint.Tests`. The Windows workflow checks the MSIX metadata, signs the package with a preview certificate, and tests deployment in a disposable Windows runner before creating a GitHub prerelease.

Install the x64 preview on Windows 11 24H2 or later with the [x64 .NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) installed. The native print broker loads the capture task outside the preview process, so the test uses a machine-wide runtime for both processes.

### Install the preview

Download the MSIX, matching public certificate, and SHA256SUMS.txt from the same [GitHub prerelease](https://github.com/topgun1111/NicePrint/releases). Compare the published hashes with `Get-FileHash -Algorithm SHA256` on the two downloads. For this self-signed preview, use the certificate import wizard to import the matching certificate into **Local Machine → Trusted People**, then open the MSIX. Certificate import requires an administrator. Each build has its own preview certificate. Remove that certificate from Trusted People when you remove the preview or replace it with a newer build.

### Desktop smoke test

1. Confirm **NicePrint** appears in **Settings → Bluetooth & devices → Printers & scanners** and in Edge, Word and FastStone print dialogs.
2. Close NicePrint, then send a two-page job to it. Confirm the preview opens and shows both pages in order.
3. From two applications, send jobs close together. Check that each window shows its own document. Close one window without printing and confirm its job leaves the queue.
4. Select **Brother DCP-T830DW**. Print one A4 job with portrait and landscape pages, then test both duplex flip edges with a numbered two-page document. Confirm page count, scale, placement and duplex physically.
5. Import a PDF and image directly. Print to Microsoft Print to PDF first if installed, then check copies and duplex on the Brother.
6. On a test machine or VM, verify upgrade and uninstall behavior including removal of the NicePrint queue.

## Next phases

After the Windows print path passes, add A4 and other output paper selection, multi-up, booklet layout, grayscale, lighten, borders, binding and gutters. Then add page and job editing, notes and more graphics controls. New features can reuse the same layout and output pipeline.

Microsoft's [Print Support App sample](https://github.com/microsoft/print-oem-samples) informed the MSIX and Windows print capability definitions. The adapted capabilities file is covered by the included [Microsoft MIT notice](THIRD_PARTY_NOTICES.txt).
