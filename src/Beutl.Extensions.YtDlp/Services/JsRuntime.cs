using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Beutl.Extensions.YtDlp.Services;

// A JavaScript runtime that yt-dlp can solve YouTube's challenges with. Name is the one `--js-runtimes` takes.
public sealed partial record JsRuntime(string Name, string Path)
{
    // The first release of yt-dlp that knows `--js-runtimes`.
    private static readonly Version s_firstYtDlpVersion = new(2025, 11, 12);

    internal string Argument => $"{Name}:{Path}";

    internal static bool IsSupportedBy(string? ytDlpVersion)
        => Version.TryParse(ytDlpVersion, out Version? version) && version >= s_firstYtDlpVersion;

    public static string DenoFileName => FileName("deno");

    // Installed next to yt-dlp, so that uninstalling yt-dlp removes it too.
    public static string ManagedDenoPath => System.IO.Path.Combine(YtDlpLocator.InstallDirectory, DenoFileName);

    // Deno is what yt-dlp recommends and runs the challenges with the fewest permissions. Bun is left out, as yt-dlp
    // deprecated it and runs it without restrictions, and QuickJS for its slowness.
    public static JsRuntime? Resolve()
    {
        foreach (string candidate in GetDenoCandidates().Distinct())
        {
            if (IsUsable("deno", candidate)) return new JsRuntime("deno", candidate);
        }

        foreach (string candidate in GetNodeCandidates().Distinct())
        {
            if (IsUsable("node", candidate)) return new JsRuntime("node", candidate);
        }

        return null;
    }

    internal static bool IsUsable(string name, string path)
        => File.Exists(path) && ReadVersionOutput(path) is { } output && IsSupportedVersion(name, output);

    // The minimum versions of https://github.com/yt-dlp/yt-dlp/wiki/EJS.
    internal static bool IsSupportedVersion(string name, string output)
    {
        Match match = VersionRegex().Match(output.Trim());
        if (!match.Success || !Version.TryParse(match.Groups["version"].Value, out Version? version)) return false;

        bool isDeno = match.Groups["deno"].Success;
        return name switch
        {
            "deno" => isDeno && version >= new Version(2, 3, 0),
            "node" => !isDeno && version >= new Version(22, 0, 0),
            _ => false,
        };
    }

    [GeneratedRegex(@"^(?:(?<deno>deno )|v)(?<version>\d+\.\d+\.\d+)")]
    private static partial Regex VersionRegex();

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string FileName(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    private static IEnumerable<string> GetDenoCandidates()
    {
        yield return ManagedDenoPath;
        foreach (string candidate in InDirectories(YtDlpLocator.GetSearchDirectories(), "deno")) yield return candidate;

        if (Environment.GetEnvironmentVariable("DENO_INSTALL") is { Length: > 0 } root)
            yield return System.IO.Path.Combine(root, "bin", DenoFileName);
        yield return System.IO.Path.Combine(Home, ".deno", "bin", DenoFileName);
        foreach (string directory in GetWindowsDirectories()) yield return System.IO.Path.Combine(directory, DenoFileName);
    }

    private static IEnumerable<string> GetNodeCandidates()
    {
        foreach (string candidate in InDirectories(YtDlpLocator.GetSearchDirectories(), "node")) yield return candidate;

        if (OperatingSystem.IsWindows())
        {
            yield return System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
            foreach (string directory in GetWindowsDirectories()) yield return System.IO.Path.Combine(directory, "node.exe");
            yield break;
        }

        // Version managers put Node on PATH only in a shell, which a GUI app does not have. Their own binaries are
        // preferred to shims, which may try to install something.
        string[] roots =
        [
            System.IO.Path.Combine(Home, ".vite-plus", "js_runtime", "node"),
            System.IO.Path.Combine(Home, ".nvm", "versions", "node"),
            System.IO.Path.Combine(Home, ".local", "share", "mise", "installs", "node"),
            System.IO.Path.Combine(Home, ".asdf", "installs", "nodejs"),
            System.IO.Path.Combine(Home, ".local", "share", "fnm", "node-versions"),
            System.IO.Path.Combine(Home, "Library", "Application Support", "fnm", "node-versions"),
        ];
        foreach (string root in roots)
        {
            foreach (string directory in GetVersionDirectories(root))
            {
                yield return System.IO.Path.Combine(directory, "bin", "node");
                yield return System.IO.Path.Combine(directory, "installation", "bin", "node");
            }
        }

        yield return System.IO.Path.Combine(Home, ".volta", "bin", "node");
    }

    private static IEnumerable<string> GetWindowsDirectories()
    {
        if (!OperatingSystem.IsWindows()) yield break;

        yield return System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links");
        yield return System.IO.Path.Combine(Home, "scoop", "shims");
    }

    private static IEnumerable<string> InDirectories(IEnumerable<string> directories, string name)
    {
        foreach (string directory in directories)
        {
            // A relative entry would depend on the working directory.
            if (System.IO.Path.IsPathFullyQualified(directory)) yield return System.IO.Path.Combine(directory, FileName(name));
        }
    }

    // Newest first.
    private static IEnumerable<string> GetVersionDirectories(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return [];
            return Directory.GetDirectories(root)
                .Select(d => (Directory: d, Version: Version.TryParse(System.IO.Path.GetFileName(d).TrimStart('v'), out Version? v) ? v : null))
                .Where(d => d.Version != null)
                .OrderByDescending(d => d.Version)
                .Select(d => d.Directory)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string? ReadVersionOutput(string path)
    {
        var startInfo = new ProcessStartInfo(path)
        {
            ArgumentList = { "--version" },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        try
        {
            using Process? process = Process.Start(startInfo);
            if (process == null) return null;

            Task<string> output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10000) || !output.Wait(1000))
            {
                try { process.Kill(entireProcessTree: true); }
                catch { /* best effort */ }
                return null;
            }

            return process.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
