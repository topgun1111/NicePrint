using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Setup
{
    private const string Title = "NicePrint Preview Setup";
    private static readonly string LogFile = Path.Combine(Path.GetTempPath(), "NicePrint-Setup.log");

    [STAThread]
    private static int Main(string[] args)
    {
        bool quiet = Array.IndexOf(args, "--quiet") >= 0;
        bool prerequisitesOnly = Array.IndexOf(args, "--prerequisites") >= 0;
        if (quiet || prerequisitesOnly)
            return Install(quiet, prerequisitesOnly, null);

        Application.EnableVisualStyles();
        using (var window = new Form
        {
            Text = Title,
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            ControlBox = false,
            ClientSize = new System.Drawing.Size(420, 96)
        })
        {
            var status = new Label { Left = 18, Top = 18, Width = 384, Height = 24, Text = "Preparing NicePrint…" };
            var bar = new ProgressBar { Left = 18, Top = 54, Width = 384, Height = 16,
                Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
            window.Controls.Add(status);
            window.Controls.Add(bar);
            int result = 1;
            window.Shown += async delegate
            {
                var progress = new Progress<string>(message => status.Text = message);
                result = await Task.Run(() => Install(false, false, progress));
                window.Close();
            };
            Application.Run(window);
            return result;
        }
    }

    private static int Install(bool quiet, bool prerequisitesOnly, IProgress<string> progress)
    {
        try
        {
            var os = Environment.OSVersion.Version;
            if (os.Major != 10 || os.Build < 26100 || !Environment.Is64BitOperatingSystem)
                throw new InvalidOperationException("NicePrint requires Windows 11 24H2 or newer on a 64-bit PC.");

            if (IsAdministrator())
            {
                if (progress != null)
                    progress.Report("Preparing the certificate and Windows runtime…");
                InstallPrerequisites();
            }
            else
            {
                if (prerequisitesOnly)
                    throw new InvalidOperationException("Administrator approval is required to prepare NicePrint.");

                // Elevate the prerequisites only. Package registration belongs to the launching user.
                var elevation = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    quiet ? "--prerequisites --quiet" : "--prerequisites")
                {
                    UseShellExecute = true,
                    Verb = "runas"
                };
                if (progress != null)
                    progress.Report("Waiting for administrator approval and prerequisites…");
                int elevatedStatus = Run(elevation);
                if (elevatedStatus != 0)
                    return elevatedStatus;
            }

            if (prerequisitesOnly)
                return 0;

            if (progress != null)
                progress.Report("Installing NicePrint and its virtual printer…");
            InstallPackage();
            Report("NicePrint was installed. Choose NicePrint in the Windows print dialog.", false, quiet);
            return 0;
        }
        catch (Win32Exception error)
        {
            if (error.NativeErrorCode == 1223)
            {
                Report("Setup was canceled before administrator approval.", true, quiet);
                return 2;
            }
            Report(error.Message, true, quiet);
            return 1;
        }
        catch (Exception error)
        {
            Report(error.Message, true, quiet);
            return 1;
        }
    }

    private static bool IsAdministrator()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void InstallPrerequisites()
    {
        if (!RuntimeInstalled())
        {
            WithPayload("runtime.exe", PayloadHashes.Runtime, delegate(string runtime)
            {
                var command = new ProcessStartInfo(runtime, "/install /quiet /norestart")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                int status = Run(command);
                if (status == 3010)
                    throw new InvalidOperationException("Restart Windows to finish installing .NET, then open NicePrint Setup again.");
                if (status != 0 || !RuntimeInstalled())
                    throw new InvalidOperationException("Microsoft .NET 10 Runtime setup failed (exit code " + status + ").");
            });
        }

        using (var resource = OpenPayload("certificate.cer"))
        using (var bytes = new MemoryStream())
        {
            resource.CopyTo(bytes);
            bytes.Position = 0;
            Verify(bytes, PayloadHashes.Certificate);
            using (var certificate = new X509Certificate2(bytes.ToArray()))
            using (var store = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine))
            {
                store.Open(OpenFlags.ReadWrite);
                if (store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, false).Count == 0)
                    store.Add(certificate);
            }
        }
    }

    private static bool RuntimeInstalled()
    {
        string runtimeRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"dotnet\shared\Microsoft.NETCore.App");
        if (!Directory.Exists(runtimeRoot))
            return false;

        foreach (string directory in Directory.GetDirectories(runtimeRoot, "10.*"))
        {
            Version version;
            // A preview runtime does not satisfy a stable net10.0 app by default.
            if (Version.TryParse(Path.GetFileName(directory), out version) &&
                File.Exists(Path.Combine(directory, "Microsoft.NETCore.App.deps.json")))
                return true;
        }
        return false;
    }

    private static void InstallPackage()
    {
        WithPayload("NicePrint.msix", PayloadHashes.Package, delegate(string package)
        {
            string quotedPath = "'" + package.Replace("'", "''") + "'";
            string command = "$ErrorActionPreference = 'Stop'; try { " +
                "Add-AppxPackage -Path " + quotedPath + "; " +
                "$app = Get-AppxPackage -Name 'topgun1111.NicePrint'; " +
                "if (-not $app -or $app.Version -ne [version]'" + PayloadHashes.Version + "') " +
                "{ throw 'Windows did not register the expected NicePrint package.' }; exit 0 " +
                "} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }";
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var install = new ProcessStartInfo(powershell, "-NoProfile -NonInteractive -EncodedCommand " + encoded)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            using (var process = Process.Start(install))
            {
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("Windows could not install NicePrint. " + error.Trim());
            }
        });
    }

    private static int Run(ProcessStartInfo command)
    {
        using (var process = Process.Start(command))
        {
            process.WaitForExit();
            return process.ExitCode;
        }
    }

    private static void WithPayload(string name, string hash, Action<string> action)
    {
        string directory = Path.Combine(Path.GetTempPath(), "NicePrint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, name);
            using (var source = OpenPayload(name))
            using (var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                source.CopyTo(target);

            using (var verified = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Verify(verified, hash);
                action(file);
            }
        }
        finally
        {
            try { Directory.Delete(directory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static Stream OpenPayload(string name)
    {
        Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (resource == null)
            throw new InvalidDataException("The setup file is incomplete: " + name);
        return resource;
    }

    private static void Verify(Stream data, string expected)
    {
        using (var sha = SHA256.Create())
        {
            string hash = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
            if (!string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A bundled installation file failed its SHA-256 check.");
        }
    }

    private static void Report(string message, bool error, bool quiet)
    {
        try { File.AppendAllText(LogFile, DateTimeOffset.Now + " " + message + Environment.NewLine); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        if (!quiet)
            MessageBox.Show(message, Title, MessageBoxButtons.OK,
                error ? MessageBoxIcon.Error : MessageBoxIcon.Information);
    }
}
