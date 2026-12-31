using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;

namespace Pomodoro;

// Only signed release metadata is accepted. A checksum supplied by GitHub alone is not trust.
public record ReleaseManifest(string Version, string File, string Sha256, long Size, string Notes);
public sealed class ReleaseUpdates(HttpClient http, string publicKey)
{
    const string Releases = "https://github.com/ICoraSanI/Smart-Pomodoro/releases/";
    public static Version Installed => typeof(ReleaseUpdates).Assembly.GetName().Version!;
    public ReleaseManifest Verify(byte[] manifest, byte[] signature)
    {
        using var key = RSA.Create();
        key.ImportFromPem(publicKey);
        if (key.KeySize < 2048 || !key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("Release signature is invalid.");
        var release = JsonSerializer.Deserialize<ReleaseManifest>(manifest) ?? throw new InvalidDataException("Missing release metadata.");
        if (!Version.TryParse(release.Version, out var version) || version.Build < 0 || version.Revision >= 0 || version.ToString(3) != release.Version ||
            release.File != $"SmartPomodoro-{release.Version}-Setup.exe" || release.Size <= 0 || release.Size > 500_000_000 ||
            release.Notes == null || release.Sha256 == null || release.Sha256.Length != 64 || !release.Sha256.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid release metadata.");
        return release;
    }
    public async Task<ReleaseManifest> Check(CancellationToken cancel)
    {
        async Task<byte[]> Fetch(string file, int maximum)
        {
            using var response = await http.GetAsync(Releases + "latest/download/" + file, HttpCompletionOption.ResponseHeadersRead, cancel);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            var buffer = new byte[maximum + 1];
            int length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, cancel);
            if (length > maximum) throw new InvalidDataException("Release metadata is too large.");
            return buffer[..length];
        }
        var manifest = await Fetch("update.json", 256 * 1024);
        var signature = await Fetch("update.sig", 1024);
        return Verify(manifest, signature);
    }
    public static bool Newer(ReleaseManifest release) => Version.Parse(release.Version) > new Version(Installed.Major, Installed.Minor, Installed.Build);
    public async Task<string> Download(ReleaseManifest release, string folder, IProgress<long>? progress, CancellationToken cancel)
    {
        if (!Newer(release)) throw new InvalidOperationException("Not a newer release.");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, release.File);
        if (await Matches(release, path, cancel)) return path;
        var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            using var response = await http.GetAsync(Releases + "download/v" + release.Version + "/" + release.File, HttpCompletionOption.ResponseHeadersRead, cancel);
            response.EnsureSuccessStatusCode();
            await using (var input = await response.Content.ReadAsStreamAsync(cancel))
            await using (var output = File.Create(temporary))
            {
                byte[] buffer = new byte[65536];
                long total = 0;
                int count;
                while ((count = await input.ReadAsync(buffer, cancel)) > 0)
                {
                    total += count;
                    if (total > release.Size) throw new InvalidDataException("Download exceeds signed size.");
                    await output.WriteAsync(buffer.AsMemory(0, count), cancel);
                    progress?.Report(total);
                }
            }
            if (!await Matches(release, temporary, cancel)) throw new InvalidDataException("Installer checksum does not match signed release.");
            File.Move(temporary, path, true);
            return path;
        }
        finally { File.Delete(temporary); }
    }
    static async Task<bool> Matches(ReleaseManifest release, string file, CancellationToken cancel)
    {
        if (!File.Exists(file) || new FileInfo(file).Length != release.Size) return false;
        await using var stream = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public static void ValidateInstaller(ReleaseManifest release, string path, string publisher)
    {
        if (!Newer(release) || Path.GetFileName(path) != release.File || publisher.Length != 64)
            throw new InvalidDataException("A trusted publisher and newer release are required.");
        using var locked = File.OpenRead(path);
        if (locked.Length != release.Size || !Convert.ToHexString(SHA256.HashData(locked)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Installer checksum changed.");
        PublisherTrust.Verify(path, publisher);
    }
}

static class PublisherTrust
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfo
    {
        public uint Size;
        public string Path;
        public nint Handle, Subject;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public uint Size;
        public nint Policy, Client;
        public uint UI, Revocation, Choice;
        public nint File;
        public uint Action;
        public nint State, Url;
        public uint Flags, Context;
        public nint Settings;
    }
    [DllImport("wintrust.dll", ExactSpelling = true)]
    static extern int WinVerifyTrust(nint window, in Guid action, ref TrustData data);

    public static void Verify(string path, string publisher)
    {
        var file = new FileInfo { Size = (uint)Marshal.SizeOf<FileInfo>(), Path = path };
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
        Marshal.StructureToPtr(file, pointer, false);
        try
        {
            var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), UI = 2, Choice = 1, File = pointer, Flags = 0x80 };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            if (WinVerifyTrust(-1, action, ref data) != 0) throw new InvalidDataException("Windows rejected the installer signature.");
            // The Windows API extracts the signer from a PE file after WinVerifyTrust.
#pragma warning disable SYSLIB0057
            using var certificate = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            if (!certificate.GetCertHashString(HashAlgorithmName.SHA256).Equals(publisher, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected installer publisher.");
        }
        finally
        {
            Marshal.DestroyStructure<FileInfo>(pointer);
            Marshal.FreeHGlobal(pointer);
        }
    }
}

public sealed partial class Shell
{
    readonly CancellationTokenSource updateCancellation = new();
    readonly HttpClient updateHttp = new() { Timeout = TimeSpan.FromMinutes(10) };
    ReleaseManifest? availableRelease;
    readonly TextBlock updateStatus = Text("Not checked");
    readonly TextBlock updateDetails = Text("");
    readonly TextBlock lastCheckText = Text("Never checked");
    string? verifiedInstaller;
    Task? updateTask;
    bool installRequested;
    DateTime lastUpdateCheck;
    DateTime nextReminder;
    readonly string? updateKey = Embedded("update-public.pem");
    static string? Embedded(string name)
    {
        using var stream = typeof(Shell).Assembly.GetManifestResourceStream(name);
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }

    Task CheckUpdate(bool download = false)
    {
        if (exiting) return Task.CompletedTask;
        if (updateTask is { IsCompleted: false }) return updateTask;
        return updateTask = CheckUpdateCore(download);
    }

    async Task CheckUpdateCore(bool download)
    {
        lastUpdateCheck = DateTime.Now;
        lastCheckText.Text = $"Last check {lastUpdateCheck:g}";
        try
        {
            var key = updateKey ?? throw new InvalidOperationException("Signed updates require owner configuration.");
            var updater = new ReleaseUpdates(updateHttp, key);
            updateStatus.Text = "Checking for updates…";
            var release = await updater.Check(updateCancellation.Token);
            if (availableRelease != release) verifiedInstaller = null;
            availableRelease = release;
            updateDetails.Text = $"Latest version {release.Version} · {release.Size / 1048576d:0.0} MB\n{release.Notes}";
            if (!ReleaseUpdates.Newer(release))
            {
                updateStatus.Text = "Already up to date";
                return;
            }
            updateStatus.Text = $"Smart Pomodoro {release.Version} is available";
            if (download)
            {
                var progress = new Progress<long>(n => updateStatus.Text = $"Downloading {release.Version} · {n * 100 / release.Size}%");
                verifiedInstaller = await updater.Download(release, Path.Combine(vm.Store.Folder, "updates"), progress, updateCancellation.Token);
                updateStatus.Text = Embedded("publisher.sha256") == null
                    ? "Downloaded. Installation requires a configured publisher."
                    : "Downloaded. Ready for installation.";
            }
            if (!exiting && DateTime.Now >= nextReminder)
            {
                Notify($"Smart Pomodoro {release.Version} available · {release.Size / 1048576d:0.0} MB", "update");
                vm.Message(updateStatus.Text);
                nextReminder = DateTime.Now.AddHours(24);
            }
        }
        catch (OperationCanceledException) when (exiting) { }
        catch (Exception ex) { updateStatus.Text = "Update unavailable. " + ex.Message; }
    }

    void PeriodicUpdateCheck()
    {
        if (handle == 0 || updateKey == null) return;
        int hours = vm.Num("update_hours", 24, 1, 168);
        if ((DateTime.Now - lastUpdateCheck).TotalHours >= (vm.Flag("efficiency") ? hours * 2 : hours))
            _ = CheckUpdate(vm.Get("update_mode", "Download") != "Notify");
    }

    async Task InstallUpdate()
    {
        if (vm.Active) throw new InvalidOperationException("Finish or stop your study plan before installing.");
        if (verifiedInstaller == null) await CheckUpdate(true);
        if (verifiedInstaller == null || availableRelease == null) return;
        if (Embedded("publisher.sha256") == null) throw new InvalidOperationException("The owner must configure the trusted publisher.");
        if (!await Confirm($"Exit and install Smart Pomodoro {availableRelease.Version}?", "Install update")) return;
        if (vm.Active) throw new InvalidOperationException("Finish or stop your study plan before installing.");
        installRequested = true;
        await Exit();
    }

    async Task InstallOnExit()
    {
        if (!installRequested && vm.Get("update_mode") != "On exit") return;
        bool automatic = !installRequested;
        if (verifiedInstaller is not string path || availableRelease is not ReleaseManifest release) return;
        var publisher = Embedded("publisher.sha256");
        if (publisher == null) return;
        try
        {
            await Task.Run(() => ReleaseUpdates.ValidateInstaller(release, path, publisher));
            Program.AfterExit = () =>
            {
                using var locked = File.OpenRead(path);
                ReleaseUpdates.ValidateInstaller(release, path, publisher);
                string options = automatic ? "/VERYSILENT /NORESTART" : "/NORESTART";
                Process.Start(new ProcessStartInfo(path, options) { UseShellExecute = false });
            };
        }
        catch (Exception ex)
        {
            updateStatus.Text = "Installation blocked. " + ex.Message;
            try { await vm.Set("update_error", updateStatus.Text); }
            catch (Exception ex2) { vm.Message(ex2.Message); }
        }
    }

    Control UpdateSettings()
    {
        var mode = Choice(["Notify", "Download", "On exit"], vm.Get("update_mode", "Download"));
        var hours = Number(vm.Num("update_hours", 24, 1, 168), 1, 168);
        var status = Text(updateStatus.Text ?? "");
        var details = Text(updateDetails.Text ?? "");
        var lastCheck = Text(lastCheckText.Text ?? "");
        lastCheck.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding("Text") { Source = lastCheckText });
        status.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding("Text") { Source = updateStatus });
        details.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding("Text") { Source = updateDetails });
        return Card("Updates", Text($"Installed version {ReleaseUpdates.Installed.ToString(3)}"), status,
            Wrap(Field("Update mode", mode), Field("Check every (hours)", hours), Async("Save mode", async () =>
            {
                await vm.Set("update_mode", Value(mode));
                await vm.Set("update_hours", Value(hours).ToString());
            })),
            lastCheck,
            details, Text(vm.Get("update_error")),
            Wrap(Async("Check for updates", () => CheckUpdate()), Async("Download update", () => CheckUpdate(true)),
                Async("Install update", InstallUpdate), Async("Update now", InstallUpdate), Button("View release notes", () => vm.Message(availableRelease?.Notes ?? "Check for updates first.")),
                Button("Remind me later", () =>
                {
                    nextReminder = DateTime.Now.AddHours(4);
                    vm.Message("Reminder postponed.");
                })));
    }
}
