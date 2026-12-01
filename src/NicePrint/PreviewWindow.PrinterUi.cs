using System.Diagnostics;
using NicePrint.Core;

namespace NicePrint;

internal enum PrinterUiAction { Preferences, Queue }

internal sealed partial class PreviewWindow
{
    internal static ProcessStartInfo PrinterUiCommand(string printer, PrinterUiAction action)
    {
        if (string.IsNullOrWhiteSpace(printer) || PrintGeometry.IsNicePrintQueue(printer))
            throw new InvalidOperationException("Select an output printer first.");
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "rundll32.exe"),
            UseShellExecute = false
        };
        start.ArgumentList.Add(Path.Combine(Environment.SystemDirectory, "printui.dll") + ",PrintUIEntry");
        start.ArgumentList.Add(action switch
        {
            PrinterUiAction.Preferences => "/e",
            PrinterUiAction.Queue => "/o",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        });
        start.ArgumentList.Add("/n");
        start.ArgumentList.Add(printer);
        return start;
    }

    private void OpenSelectedPrinterUi(PrinterUiAction action)
    {
        if (closing || printers.SelectedItem is not string queue) return;
        try
        {
            using var process = Process.Start(PrinterUiCommand(queue, action));
            if (process is null)
                throw new InvalidOperationException("Windows did not start the printer dialog.");
            status.Text = action == PrinterUiAction.Preferences
                ? $"Opened printing preferences for {queue}. Maintenance options depend on the installed driver."
                : $"Opened Windows print queue for {queue}.";
        }
        catch (Exception error)
        {
            Trace.TraceError("Printer dialog: {0}", error);
            status.Text = $"Could not open printer dialog: {error.Message}";
        }
    }
}
