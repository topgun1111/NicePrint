using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.Graphics.Printing.Workflow;

namespace NicePrint;

public sealed class App : Application
{
    private PreviewWindow? window;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        var job = activation.Data as PrintWorkflowJobActivatedEventArgs;
        window = new PreviewWindow(job?.Session);
        window.Activate();
        window.StartCapture();
    }
}
