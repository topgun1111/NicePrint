using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NicePrint.Core;
using Windows.Security.Credentials;
using Package = Windows.ApplicationModel.Package;

namespace NicePrint;

internal sealed partial class PreviewWindow
{
    private const string UpdateRepository = "https://api.github.com/repos/topgun1111/NicePrint";
    private const string CredentialResource = "NicePrint.GitHub.Update";
    private const string CredentialUser = "read-only";
    private string? sessionUpdateToken;

    private ContentDialog UpdateDialog(string title, object content, string close = "Close") => new()
    {
        XamlRoot = ((FrameworkElement)Content).XamlRoot,
        Title = title, Content = content, CloseButtonText = close
    };

    private async Task<string?> GetUpdateTokenAsync()
    {
        if (!string.IsNullOrWhiteSpace(sessionUpdateToken)) return sessionUpdateToken;
        try
        {
            var credential = new PasswordVault().Retrieve(CredentialResource, CredentialUser);
            credential.RetrievePassword();
            if (!string.IsNullOrWhiteSpace(credential.Password))
                return sessionUpdateToken = credential.Password;
        }
        catch { /* No saved credential. */ }

        var password = new PasswordBox { PlaceholderText = "Fine-grained GitHub token" };
        var remember = new CheckBox { Content = "Remember in Windows Credential Locker" };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = "Anonymous release access was denied. If this repository is private, use a fine-grained GitHub token limited to topgun1111/NicePrint with Contents: read-only. No write permissions are needed.",
            TextWrapping = TextWrapping.Wrap
        });
        var link = new HyperlinkButton { Content = "Create a restricted GitHub token",
            NavigateUri = new Uri("https://github.com/settings/personal-access-tokens/new") };
        panel.Children.Add(link);
        panel.Children.Add(password);
        panel.Children.Add(remember);
        var dialog = UpdateDialog("GitHub update access", panel, "Cancel");
        dialog.PrimaryButtonText = "Continue";
        dialog.DefaultButton = ContentDialogButton.Primary;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        string token = password.Password.Trim();
        password.Password = "";
        if (string.IsNullOrWhiteSpace(token)) return null;
        // Save only after the user opts in; never write a token into app settings or logs.
        sessionUpdateToken = token;
        if (remember.IsChecked == true)
        {
            try { new PasswordVault().Add(new PasswordCredential(CredentialResource, CredentialUser, token)); }
            catch { status.Text = "Credential Locker unavailable; token will be used for this session only."; }
        }
        return token;
    }

    private void ForgetUpdateCredential()
    {
        sessionUpdateToken = null;
        try
        {
            var vault = new PasswordVault();
            vault.Remove(vault.Retrieve(CredentialResource, CredentialUser));
        }
        catch { /* Nothing saved. */ }
        status.Text = "Saved update credential removed.";
    }

    private static async Task<HttpResponseMessage> GetUpdateResponseAsync(HttpClient client, string? token,
        string suffix, string accept, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, UpdateRepository + suffix);
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.UserAgent.ParseAdd("NicePrint-Updater/1.0");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        // HttpClient clears the Authorization header on redirects to the asset host.
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        if (!response.IsSuccessStatusCode)
        {
            var code = response.StatusCode;
            bool rateLimited = code == HttpStatusCode.TooManyRequests ||
                (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0"));
            response.Dispose();
            if (rateLimited)
                throw new InvalidOperationException("GitHub's update request limit was reached. Try again later.");
            if (code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                throw new UnauthorizedAccessException("GitHub denied update access. Check the token's expiry and read-only access to NicePrint.");
            throw new InvalidOperationException($"GitHub update request failed (HTTP {(int)code}).");
        }
        return response;
    }

    private static async Task<HttpResponseMessage> GetUpdateAssetAsync(HttpClient client, string? token,
        UpdateRelease release, UpdateAsset asset, CancellationToken cancellation)
    {
        if (token is not null)
            return await GetUpdateResponseAsync(client, token, $"/releases/assets/{asset.Id}", "application/octet-stream", cancellation);

        // For public releases use GitHub's direct download URL, not the asset metadata endpoint.
        var url = "https://github.com/topgun1111/NicePrint/releases/download/" +
            Uri.EscapeDataString(release.Tag) + "/" + Uri.EscapeDataString(asset.Name);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("NicePrint-Updater/1.0");
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        if (!response.IsSuccessStatusCode)
        {
            var code = response.StatusCode;
            response.Dispose();
            throw new InvalidOperationException($"GitHub release download failed (HTTP {(int)code}).");
        }
        return response;
    }

    private async Task CheckForUpdatesAsync()
    {
        string? token = null;
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        status.Text = "Checking GitHub releases…";
        UpdateRelease? release;
        try
        {
            async Task<UpdateRelease?> ReadReleasesAsync(string? credential)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                using var response = await GetUpdateResponseAsync(client, credential, "/releases?per_page=100",
                    "application/vnd.github+json", timeout.Token);
                return UpdateRelease.Latest(await response.Content.ReadAsStringAsync(timeout.Token));
            }

            try { release = await ReadReleasesAsync(null); }
            catch (UnauthorizedAccessException)
            {
                token = await GetUpdateTokenAsync();
                if (token is null) { status.Text = "Update check canceled."; return; }
                release = await ReadReleasesAsync(token);
            }
        }
        catch (UnauthorizedAccessException error)
        {
            ForgetUpdateCredential();
            status.Text = error.Message;
            await UpdateDialog("Update access failed", new TextBlock { Text = error.Message, TextWrapping = TextWrapping.Wrap }).ShowAsync();
            return;
        }

        var installed = Package.Current.Id.Version;
        var current = new Version(installed.Major, installed.Minor, installed.Build, installed.Revision);
        if (release is null || release.Version <= current)
        {
            status.Text = release is null ? "No compatible complete release was found." : $"NicePrint {current} is up to date.";
            await UpdateDialog("NicePrint updates", new TextBlock { Text = status.Text, TextWrapping = TextWrapping.Wrap }).ShowAsync();
            return;
        }

        var details = new StackPanel { Spacing = 10 };
        details.Children.Add(new TextBlock
        {
            Text = $"Installed: {current}\nAvailable: {release.Tag}\nDownload: {release.Installer.Size / 1048576d:F1} MB",
            TextWrapping = TextWrapping.Wrap
        });
        details.Children.Add(new TextBlock { Text = "Changelog" });
        details.Children.Add(new ScrollViewer { MaxHeight = 270, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = string.IsNullOrWhiteSpace(release.Notes) ? "No release notes published." : release.Notes,
                TextWrapping = TextWrapping.Wrap } });
        details.Children.Add(new TextBlock
        {
            Text = "The preview installer is unsigned; NicePrint verifies its published SHA-256 checksum. Setup may request administrator approval and permission to close NicePrint. Save or finish any pending print work first.",
            TextWrapping = TextWrapping.Wrap
        });
        var confirm = UpdateDialog("NicePrint update available", details, "Later");
        confirm.PrimaryButtonText = "Download & install";
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) { status.Text = "Update postponed."; return; }

        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = true };
        var message = new TextBlock { Text = "Downloading release checksum…", TextWrapping = TextWrapping.Wrap };
        var progressPanel = new StackPanel { Spacing = 10 };
        progressPanel.Children.Add(message);
        progressPanel.Children.Add(progress);
        var downloading = UpdateDialog("Downloading NicePrint", progressPanel, "Cancel");
        downloading.CloseButtonClick += (_, _) => cancel.Cancel();
        var shown = downloading.ShowAsync();
        string directory = Path.Combine(inboxRoot, "NicePrint-update-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, release.Installer.Name);
        bool launched = false;
        bool dialogFinished = false;
        try
        {
            Directory.CreateDirectory(directory);
            string checksum;
            using (var sums = await GetUpdateAssetAsync(client, token, release, release.Checksums, cancel.Token))
            {
                using var input = await sums.Content.ReadAsStreamAsync(cancel.Token);
                using var buffer = new MemoryStream();
                byte[] chunk = new byte[4096];
                int count;
                while ((count = await input.ReadAsync(chunk.AsMemory(), cancel.Token)) != 0)
                {
                    if (buffer.Length + count > 65536) throw new InvalidDataException("Release checksum file is too large.");
                    buffer.Write(chunk, 0, count);
                }
                checksum = UpdateRelease.ExpectedSha256(System.Text.Encoding.UTF8.GetString(buffer.ToArray()), release.Installer.Name);
            }

            using (var response = await GetUpdateAssetAsync(client, token, release, release.Installer, cancel.Token))
            using (var input = await response.Content.ReadAsStreamAsync(cancel.Token))
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
                byte[] chunk = new byte[131072];
                long received = 0;
                progress.IsIndeterminate = false;
                int count;
                while ((count = await input.ReadAsync(chunk.AsMemory(), cancel.Token)) != 0)
                {
                    received += count;
                    if (received > release.Installer.Size) throw new InvalidDataException("Installer exceeds its published size.");
                    await output.WriteAsync(chunk.AsMemory(0, count), cancel.Token);
                    hash.AppendData(chunk, 0, count);
                    progress.Value = 100d * received / release.Installer.Size;
                    message.Text = $"{received / 1048576d:F1} / {release.Installer.Size / 1048576d:F1} MB ({progress.Value:F0}%)";
                }
                if (received != release.Installer.Size ||
                    !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), checksum, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Installer checksum or size mismatch. Nothing was installed.");
            }
            cancel.Token.ThrowIfCancellationRequested();
            downloading.Hide();
            await shown;
            dialogFinished = true;
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            if (process is null) throw new InvalidOperationException("Windows did not start the verified installer.");
            launched = true;
            status.Text = "Verified installer started. Follow the Setup prompts to finish updating.";
        }
        catch (OperationCanceledException)
        {
            status.Text = "Update download canceled or timed out. Nothing was installed.";
        }
        finally
        {
            if (!dialogFinished)
            {
                downloading.Hide();
                await shown;
            }
            if (!launched)
            {
                try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
                catch { /* Windows temporary folder cleanup is the fallback. */ }
            }
        }
    }
}
