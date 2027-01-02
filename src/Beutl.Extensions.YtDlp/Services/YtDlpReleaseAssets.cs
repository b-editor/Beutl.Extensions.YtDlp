using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Beutl.RuntimeComponents;

namespace Beutl.Extensions.YtDlp.Services;

public enum HostPlatform
{
    Windows,
    MacOS,
    Linux,
    Other,
}

public static class YtDlpReleaseAssets
{
    public const string LatestReleaseBaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";

    // Limits how often one address may ask, so an installation does not depend on it.
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest";

    public const string LatestDenoReleaseBaseUrl = "https://github.com/denoland/deno/releases/latest/download/";

    public const string ChecksumsAssetName = "SHA2-256SUMS";

    public static HostPlatform CurrentPlatform =>
        OperatingSystem.IsWindows() ? HostPlatform.Windows
        : OperatingSystem.IsMacOS() ? HostPlatform.MacOS
        : OperatingSystem.IsLinux() ? HostPlatform.Linux
        : HostPlatform.Other;

    public static string? GetAssetName() => GetAssetName(CurrentPlatform, RuntimeInformation.OSArchitecture);

    // The "unpackaged" zip builds (PyInstaller onedir). The single-file executables unpack ~40 MB
    // into a temp directory on every launch, which costs several seconds per yt-dlp call; the
    // unpackaged builds start in well under a second. Returns null when no build exists.
    public static string? GetAssetName(HostPlatform platform, Architecture architecture)
    {
        return platform switch
        {
            HostPlatform.Windows => architecture switch
            {
                Architecture.X64 => "yt-dlp_win.zip",
                Architecture.X86 => "yt-dlp_win_x86.zip",
                Architecture.Arm64 => "yt-dlp_win_arm64.zip",
                _ => null,
            },
            // Universal binary.
            HostPlatform.MacOS => "yt-dlp_macos.zip",
            HostPlatform.Linux => architecture switch
            {
                Architecture.X64 => "yt-dlp_linux.zip",
                Architecture.Arm64 => "yt-dlp_linux_aarch64.zip",
                Architecture.Arm => "yt-dlp_linux_armv7l.zip",
                _ => null,
            },
            _ => null,
        };
    }

    internal static string? GetDenoAssetName() => GetDenoAssetName(CurrentPlatform, RuntimeInformation.OSArchitecture);

    // Deno has no builds for 32-bit systems.
    internal static string? GetDenoAssetName(HostPlatform platform, Architecture architecture)
    {
        string? cpu = architecture switch
        {
            Architecture.X64 => "x86_64",
            Architecture.Arm64 => "aarch64",
            _ => null,
        };
        string? system = platform switch
        {
            HostPlatform.Windows => "pc-windows-msvc",
            HostPlatform.MacOS => "apple-darwin",
            HostPlatform.Linux => "unknown-linux-gnu",
            _ => null,
        };
        return cpu != null && system != null ? $"deno-{cpu}-{system}.zip" : null;
    }

    // Deno's `.sha256sum` files hold one hash: as "<hash>  <file name>", or for Windows as PowerShell prints it.
    internal static string? FindDenoChecksum(string checksumText)
    {
        Match match = Regex.Match(checksumText, "(?<![0-9a-fA-F])[0-9a-fA-F]{64}(?![0-9a-fA-F])");
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    // SHA2-256SUMS lines look like "<64 hex chars>  <file name>".
    public static string? FindChecksum(string checksumsText, string assetName)
    {
        foreach (string rawLine in checksumsText.Split('\n'))
        {
            string line = rawLine.Trim();
            int separator = line.IndexOf(' ');
            if (separator <= 0) continue;

            string name = line[separator..].Trim().TrimStart('*');
            if (string.Equals(name, assetName, StringComparison.Ordinal))
            {
                return line[..separator].ToLowerInvariant();
            }
        }

        return null;
    }

    // What GitHub's API says of a release: its version, and how large its build for this machine is.
    internal static RuntimeComponentRelease DescribeRelease(JsonElement release, string? assetName, string? installedVersion, bool lacksPart = false)
    {
        string? version = release.GetProperty("tag_name").GetString();
        long? size = release.GetProperty("assets").EnumerateArray()
            .Where(asset => asset.GetProperty("name").GetString() == assetName)
            .Select(asset => (long?)asset.GetProperty("size").GetInt64())
            .FirstOrDefault();
        // The versions are dates, such as 2026.12.12, to which a nightly build adds the time.
        bool isUpdate = Version.TryParse(version, out Version? latest)
            && Version.TryParse(installedVersion, out Version? installed)
            && latest > installed;
        return new RuntimeComponentRelease(version, size, isUpdate || lacksPart);
    }
}
