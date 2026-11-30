using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.Graphics.Printing.Workflow;
using Windows.Storage;

namespace NicePrint;

public sealed partial class App : Application
{
    private PreviewWindow? window;
    private bool smokeTest;

    public App()
    {
        smokeTest = Environment.GetCommandLineArgs().Contains("--startup-smoke-test", StringComparer.Ordinal);
        UnhandledException += (_, args) => WriteFailure(args.Exception);
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        smokeTest |= args.Arguments == "--startup-smoke-test";
        try
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            var job = activation?.Data as PrintWorkflowJobActivatedEventArgs;
            window = new PreviewWindow(job?.Session);
            if (smokeTest && window.Content is FrameworkElement root)
                root.Loaded += (_, _) => WriteSmokeReady();
            window.Activate();
            window.StartCapture();
        }
        catch (Exception error)
        {
            WriteFailure(error);
            if (!smokeTest)
                MessageBox(IntPtr.Zero,
                    $"NicePrint could not open its window (0x{error.HResult:X8}).\n\n" +
                    $"Startup log: {LogPath("NicePrint-startup.log")}",
                    "NicePrint startup error", 0x10);
            Exit();
        }
    }

    private static void WriteSmokeReady()
    {
        try { File.WriteAllText(LogPath("NicePrint-startup.ready"), Environment.ProcessId.ToString()); }
        catch (Exception error) { WriteFailure(error); }
    }

    private static void WriteFailure(Exception error)
    {
        try
        {
            File.AppendAllText(LogPath("NicePrint-startup.log"),
                $"{DateTimeOffset.Now:O} {error}\n");
        }
        catch (Exception loggingError)
        {
            System.Diagnostics.Trace.TraceError(loggingError.Message);
        }
    }

    private static string LogPath(string file) => Path.Combine(ApplicationData.Current.LocalFolder.Path, file);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW", ExactSpelling = true)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}
