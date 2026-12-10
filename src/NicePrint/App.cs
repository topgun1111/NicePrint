using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using NicePrint.Core;
using Package = Windows.ApplicationModel.Package;
using Microsoft.Windows.AppLifecycle;
using Windows.Graphics.Printing.Workflow;
using Windows.Storage;
using Windows.ApplicationModel.Activation;

namespace NicePrint;

public sealed partial class App : Application
{
    private PreviewWindow? window;
    private bool smokeTest;
    private const string WorkspaceKey = "NicePrint.Workspace.v1";
    private PrintWorkflowJobUISession? captureSession;

    public App()
    {
        smokeTest = Environment.GetCommandLineArgs().Contains("--startup-smoke-test", StringComparer.Ordinal);
        UnhandledException += (_, args) => WriteFailure(args.Exception);
        InitializeComponent();
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        smokeTest |= args.Arguments == "--startup-smoke-test";
        try
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            // Print workflow activation is job-specific: do not redirect its WinRT session.
            // A short-lived, windowless receiver hands off the PDF to the normal workspace.
            if (activation?.Data is PrintWorkflowJobActivatedEventArgs job)
            {
                StartJobReceiver(job.Session);
                return;
            }

            var primary = AppInstance.FindOrRegisterForKey(WorkspaceKey);
            if (!primary.IsCurrent)
            {
                try
                {
                    if (activation is not null)
                        await primary.RedirectActivationToAsync(activation);
                }
                catch (Exception error) { WriteFailure(error); }
                Exit();
                return;
            }

            var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            primary.Activated += (_, redirected) => dispatcher.TryEnqueue(() =>
            {
                if (window is null) return;
                if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                    presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                    presenter.Restore();
                window.Activate();
                QueueSnapshots(redirected);
            });
            window = new PreviewWindow();
            if (smokeTest && window.Content is FrameworkElement root)
                root.Loaded += (_, _) => WriteSmokeReady();
            window.Activate();
            if (args.Arguments == "--feature-smoke-test" ||
                Environment.GetCommandLineArgs().Contains("--feature-smoke-test", StringComparer.Ordinal))
                await window.RunFeatureSmokeAsync();
            else
            {
                window.StartWorkspace();
                QueueSnapshots(activation);
            }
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

    private void QueueSnapshots(AppActivationArguments? activation)
    {
        if (activation?.Data is not IFileActivatedEventArgs files || window is null)
            return;
        foreach (var file in files.Files.OfType<StorageFile>())
            window.QueueSnapshot(file);
    }

    private void StartJobReceiver(PrintWorkflowJobUISession session)
    {
        captureSession = session;
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        session.VirtualPrinterUIDataAvailable += Receive;
        session.Start();

        void Receive(PrintWorkflowJobUISession sender, PrintWorkflowVirtualPrinterUIEventArgs args)
        {
            sender.VirtualPrinterUIDataAvailable -= Receive;
            var deferral = args.GetDeferral();
            if (!dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    string temp = ApplicationData.Current.TemporaryFolder.Path;
                    string id = args.Configuration.SessionId;
                    CaptureInbox.Publish(temp,
                        Path.Combine(temp, PrintGeometry.SessionFile(id, ".pdf")),
                        args.Configuration.JobTitle);
                    // The virtual printer has delivered its document, not physically printed it.
                    // The workspace owns a separate copy and can reprint it later.
                    File.WriteAllBytes(Path.Combine(temp, PrintGeometry.SessionFile(id, ".accepted")), []);
                    if (!AppInstance.GetInstances().Any(instance => instance.Key == WorkspaceKey))
                    {
                        var entries = await Package.Current.GetAppListEntriesAsync();
                        var entry = entries.FirstOrDefault(item =>
                            item.AppInfo.AppUserModelId == Package.Current.Id.FamilyName + "!App");
                        if (entry is null || !await entry.LaunchAsync())
                            throw new InvalidOperationException("The captured job is queued, but the workspace could not be opened. Open NicePrint from Start to retrieve it.");
                    }
                }
                catch (Exception error)
                {
                    WriteFailure(error);
                    MessageBox(IntPtr.Zero, error.Message, "NicePrint capture", 0x10);
                }
                finally
                {
                    try { deferral.Complete(); }
                    finally { captureSession = null; Exit(); }
                }
            }))
                deferral.Complete();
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
