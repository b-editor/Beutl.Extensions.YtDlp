using System.Security.Cryptography;
using System.Text.Json;
using Beutl.Extensions.YtDlp.Resources;
using Beutl.Logging;
using Beutl.RuntimeComponents;
using Microsoft.Extensions.Logging;

namespace Beutl.Extensions.YtDlp.Services;

// The latest unpackaged yt-dlp build from GitHub, which Beutl installs into ~/.beutl/yt-dlp.
internal sealed class YtDlpComponent(YtDlpEnvironment? environment = null) : RuntimeComponent
{
    // Saved by Beutl, so it stays the same.
    public const string ComponentId = "Beutl.Extensions.YtDlp.yt-dlp";

    private static readonly ILogger s_logger = Log.CreateLogger<YtDlpComponent>();

    // Replaced by tests, which have a release of their own.
    internal Uri DenoReleaseBaseUri { get; init; } = new(YtDlpReleaseAssets.LatestDenoReleaseBaseUrl);

    // Replaced by tests, which have a release of their own.
    internal Uri ReleaseBaseUri { get; init; } = new(YtDlpReleaseAssets.LatestReleaseBaseUrl);

    private YtDlpEnvironment Environment => environment ?? YtDlpEnvironment.Current;

    // What the last installation of this session brought. The environment does not tell while the settings name another file.
    public string? InstalledVersion { get; private set; }

    public override string Id => ComponentId;

    public override string DisplayName => "yt-dlp";

    // Only when the user, or an agent, asks for it.
    public override RuntimeComponentAutoInstall AutoInstall => RuntimeComponentAutoInstall.Never;

    public override RuntimeComponentFailure? FindObstacle()
        => YtDlpReleaseAssets.GetAssetName() is null
            ? new RuntimeComponentFailure(RuntimeComponentFailureKind.Unsupported, Strings.UnsupportedPlatform)
            : null;

    // Not on the caller's thread: the folder in the settings, or one on PATH, can be on a network drive that does not answer.
    public override Task<RuntimeComponentInfo?> FindInstalledAsync(CancellationToken cancellationToken)
        => Task.Run(FindInstalled, cancellationToken);

    private RuntimeComponentInfo? FindInstalled()
    {
        YtDlpEnvironment environment = Environment;
        string? configured = environment.Settings.ExecutablePath.Value;
        // Where the settings name a file that is not there, this still tells of the one that can be updated and uninstalled.
        if ((YtDlpLocator.ResolveExecutable(configured) ?? YtDlpLocator.ResolveExecutable(null)) is not { } executable)
            return null;

        bool isManaged = executable == YtDlpLocator.ManagedExecutablePath;
        return new RuntimeComponentInfo(
            environment.ExecutablePath.Value == executable ? environment.Version.Value : isManaged ? InstalledVersion : null,
            Path.GetDirectoryName(executable),
            isManaged ? RuntimeComponentOrigin.Beutl : RuntimeComponentOrigin.External)
        {
            // Another one is not used for as long as the settings name this one.
            CanInstall = isManaged || string.IsNullOrWhiteSpace(configured),
        };
    }

    public override async Task<RuntimeComponentRelease?> FindReleaseAsync(
        RuntimeComponentInfo? installed, HttpClient httpClient, CancellationToken cancellationToken)
    {
        // One that something else installed is updated there.
        if (installed is { Origin: not RuntimeComponentOrigin.Beutl })
            return null;

        await using Stream stream = await httpClient.GetStreamAsync(YtDlpReleaseAssets.LatestReleaseApiUrl, cancellationToken);
        using JsonDocument release = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        // An installation from before Deno came with yt-dlp gets it through an update.
        bool lacksJsRuntime = installed != null
            && YtDlpReleaseAssets.GetDenoAssetName() != null
            && await Task.Run(JsRuntime.Resolve, cancellationToken) == null;
        return YtDlpReleaseAssets.DescribeRelease(
            release.RootElement, YtDlpReleaseAssets.GetAssetName(), installed?.Version, lacksJsRuntime);
    }

    public override async Task InstallAsync(RuntimeComponentInstallContext context, CancellationToken cancellationToken)
    {
        string assetName = YtDlpReleaseAssets.GetAssetName()
            ?? throw new PlatformNotSupportedException(Strings.UnsupportedPlatform);
        string checksums = await context.HttpClient.GetStringAsync(
            new Uri(ReleaseBaseUri, YtDlpReleaseAssets.ChecksumsAssetName), cancellationToken);
        string checksum = YtDlpReleaseAssets.FindChecksum(checksums, assetName)
            ?? throw new RuntimeComponentException($"The yt-dlp release has no checksum for {assetName}.");

        string work = context.CreateWorkDirectory(Path.GetDirectoryName(YtDlpLocator.InstallDirectory)!);
        string archive = Path.Combine(work, assetName);
        await context.DownloadAsync(
            new RuntimeComponentDownload(new Uri(ReleaseBaseUri, assetName).AbsoluteUri)
            {
                Checksum = RuntimeComponentChecksum.FromHex(HashAlgorithmName.SHA256, checksum),
            },
            archive, cancellationToken);
        string files = Path.Combine(work, "files");
        await context.ExtractAsync(archive, files, cancellationToken);
        PreparePayload(files);
        await AddDenoAsync(context, work, files, cancellationToken);

        // The first launch of freshly written binaries can take a while (the OS inspects them once). One that does not start is not kept.
        context.Report(Strings.CheckingInstallation);
        await context.MoveIntoPlaceAsync(
            files, YtDlpLocator.InstallDirectory,
            async () => InstalledVersion = await new YtDlpRunner(YtDlpLocator.ManagedExecutablePath).GetVersionAsync(cancellationToken),
            cancellationToken);

        // Before the installation ends, so that open tabs and the settings show the new version then.
        await Environment.RefreshAsync(CancellationToken.None);
    }

    // Deno is added even where Node is installed, as it runs YouTube's code with fewer permissions. yt-dlp is still
    // of use without it, so a failure here does not fail the installation.
    private async Task AddDenoAsync(
        RuntimeComponentInstallContext context, string work, string files, CancellationToken cancellationToken)
    {
        if (YtDlpReleaseAssets.GetDenoAssetName() is not { } assetName) return;

        string destination = Path.Combine(files, JsRuntime.DenoFileName);
        try
        {
            // An update of yt-dlp keeps the Deno it has.
            if (await Task.Run(() => JsRuntime.IsUsable("deno", JsRuntime.ManagedDenoPath), cancellationToken))
            {
                File.Copy(JsRuntime.ManagedDenoPath, destination, overwrite: true);
                return;
            }

            string checksums = await context.HttpClient.GetStringAsync(
                new Uri(DenoReleaseBaseUri, assetName + ".sha256sum"), cancellationToken);
            string checksum = YtDlpReleaseAssets.FindDenoChecksum(checksums)
                ?? throw new RuntimeComponentException($"The Deno release has no checksum for {assetName}.");

            string archive = Path.Combine(work, assetName);
            await context.DownloadAsync(
                new RuntimeComponentDownload(new Uri(DenoReleaseBaseUri, assetName).AbsoluteUri)
                {
                    Checksum = RuntimeComponentChecksum.FromHex(HashAlgorithmName.SHA256, checksum),
                },
                archive, cancellationToken);
            string extracted = Path.Combine(work, "deno-files");
            await context.ExtractAsync(archive, extracted, cancellationToken);

            string deno = Path.Combine(extracted, JsRuntime.DenoFileName);
            MakeExecutable(deno);
            if (!await Task.Run(() => JsRuntime.IsUsable("deno", deno), cancellationToken))
                throw new RuntimeComponentException("The downloaded Deno does not start.");

            File.Move(deno, destination, overwrite: true);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            s_logger.LogWarning(ex, "Deno could not be installed; yt-dlp is installed without it");
        }
    }

    public override async Task UninstallAsync(CancellationToken cancellationToken)
    {
        await RuntimeComponentFiles.DeleteDirectoryAsync(YtDlpLocator.InstallDirectory, cancellationToken);
        await Environment.RefreshAsync(CancellationToken.None);
    }

    // Normalizes an extracted zip so the executable sits at <dir>/yt-dlp(.exe) next to its _internal folder.
    internal static void PreparePayload(string directory)
    {
        string payloadRoot = LocatePayloadRoot(directory);
        string executable = LocateExecutable(payloadRoot)
            ?? throw new InvalidOperationException(Strings.MissingExecutableInArchive);

        string destination = Path.Combine(directory, YtDlpLocator.ExecutableFileName);
        if (!string.Equals(payloadRoot, directory, StringComparison.Ordinal))
        {
            // Hoist a single nested folder ("yt-dlp_linux/…") up to the install root. The executable
            // goes first under its final name because the folder is often named the same as it.
            File.Move(executable, destination, overwrite: true);
            foreach (string entry in Directory.EnumerateFileSystemEntries(payloadRoot).ToArray())
            {
                string target = Path.Combine(directory, Path.GetFileName(entry));
                if (Directory.Exists(entry)) Directory.Move(entry, target);
                else File.Move(entry, target, overwrite: true);
            }

            Directory.Delete(payloadRoot, recursive: true);
        }
        else if (!string.Equals(executable, destination, StringComparison.Ordinal))
        {
            File.Move(executable, destination, overwrite: true);
        }

        MakeExecutable(destination);
    }

    private static void MakeExecutable(string destination)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(destination,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    private static string LocatePayloadRoot(string directory)
    {
        if (LocateExecutable(directory) != null) return directory;

        string[] subdirectories = Directory.GetDirectories(directory);
        if (subdirectories.Length == 1 && LocateExecutable(subdirectories[0]) != null)
        {
            return subdirectories[0];
        }

        return directory;
    }

    // "yt-dlp_macos", "yt-dlp_linux_aarch64", "yt-dlp.exe" … : a top-level file named yt-dlp*.
    private static string? LocateExecutable(string directory)
    {
        return Directory.EnumerateFiles(directory)
            .Where(f =>
            {
                string name = Path.GetFileName(f);
                if (!name.StartsWith("yt-dlp", StringComparison.OrdinalIgnoreCase)) return false;
                string extension = Path.GetExtension(name);
                return OperatingSystem.IsWindows()
                    ? extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                    : extension.Length == 0;
            })
            .OrderBy(f => Path.GetFileName(f).Length)
            .FirstOrDefault();
    }
}
