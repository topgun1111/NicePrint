using NicePrint.Core;
using Windows.ApplicationModel.Background;
using Windows.Graphics.Printing.Workflow;
using Windows.Storage;
using Windows.Storage.Streams;

namespace NicePrint.Capture;

public sealed class VirtualPrinterTask : IBackgroundTask
{
    public void Run(IBackgroundTaskInstance task)
    {
        if (task.TriggerDetails is not PrintWorkflowVirtualPrinterTriggerDetails details)
            return;

        BackgroundTaskDeferral deferral = task.GetDeferral();
        var session = details.VirtualPrinterSession;
        // The cancellation callback can race with the data event and Start().
        var cancellation = new CancellationTokenSource();
        int claimed = 0;
        void OnCanceled(IBackgroundTaskInstance sender, BackgroundTaskCancellationReason reason)
        {
            cancellation.Cancel();
            if (Interlocked.Exchange(ref claimed, 1) == 0)
                deferral.Complete();
        }

        task.Canceled += OnCanceled;
        session.VirtualPrinterDataAvailable += OnData;
        try
        {
            session.Start();
        }
        catch
        {
            if (Interlocked.Exchange(ref claimed, 1) == 0)
            {
                task.Canceled -= OnCanceled;
                deferral.Complete();
            }
            throw;
        }

        async void OnData(PrintWorkflowVirtualPrinterSession sender, PrintWorkflowVirtualPrinterDataAvailableEventArgs args)
        {
            if (Interlocked.Exchange(ref claimed, 1) != 0)
                return;

            sender.VirtualPrinterDataAvailable -= OnData;
            var status = PrintWorkflowSubmittedStatus.Failed;
            StorageFile? captured = null;
            string? submittedPath = null;
            try
            {
                cancellation.Token.ThrowIfCancellationRequested();
                string id = args.Configuration.SessionId;
                var folder = ApplicationData.Current.TemporaryFolder;
                submittedPath = Path.Combine(folder.Path, PrintGeometry.SessionFile(id, ".submitted"));
                File.Delete(submittedPath);
                captured = await folder.CreateFileAsync(PrintGeometry.SessionFile(id, ".pdf"),
                    CreationCollisionOption.ReplaceExisting);
                using (var stream = await captured.OpenAsync(FileAccessMode.ReadWrite))
                using (var output = stream.GetOutputStreamAt(0))
                using (var input = args.SourceContent.GetInputStream())
                {
                    if (args.SourceContent.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
                        await RandomAccessStream.CopyAsync(input, output).AsTask(cancellation.Token);
                    else
                        await args.GetPdlConverter(PrintWorkflowPdlConversionType.XpsToPdf)
                            .ConvertPdlAsync(args.GetJobPrintTicket(), input, output).AsTask(cancellation.Token);
                    await output.FlushAsync().AsTask(cancellation.Token);
                }

                var result = await args.UILauncher.LaunchAndCompleteUIAsync().AsTask(cancellation.Token);
                status = result switch
                {
                    PrintWorkflowUICompletionStatus.Completed when File.Exists(submittedPath) =>
                        PrintWorkflowSubmittedStatus.Succeeded,
                    PrintWorkflowUICompletionStatus.Completed or PrintWorkflowUICompletionStatus.UserCanceled =>
                        PrintWorkflowSubmittedStatus.Canceled,
                    _ => PrintWorkflowSubmittedStatus.Failed
                };
            }
            catch (OperationCanceledException)
            {
                status = PrintWorkflowSubmittedStatus.Canceled;
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceError("NicePrint capture failed (0x{0:X8}).", error.HResult);
            }
            finally
            {
                try
                {
                    if (captured is not null)
                        await captured.DeleteAsync(StorageDeleteOption.PermanentDelete);
                    if (submittedPath is not null)
                        File.Delete(submittedPath);
                }
                catch (Exception error)
                {
                    System.Diagnostics.Trace.TraceWarning("NicePrint temporary file cleanup failed (0x{0:X8}).", error.HResult);
                }

                try { args.CompleteJob(status); }
                finally
                {
                    task.Canceled -= OnCanceled;
                    deferral.Complete();
                }
            }
        }
    }
}
