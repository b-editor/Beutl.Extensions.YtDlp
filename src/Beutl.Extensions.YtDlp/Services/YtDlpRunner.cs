using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Beutl.Extensions.YtDlp.Models;
using Beutl.Extensions.YtDlp.Resources;
using Beutl.Logging;
using Microsoft.Extensions.Logging;

namespace Beutl.Extensions.YtDlp.Services;

// Runs the yt-dlp executable as a child process.
public sealed class YtDlpRunner(string executablePath, JsRuntime? jsRuntime = null)
{
    private readonly ILogger _logger = Log.CreateLogger<YtDlpRunner>();

    public string ExecutablePath { get; } = executablePath;

    public JsRuntime? JsRuntime { get; } = jsRuntime;

    public async Task<string> GetVersionAsync(CancellationToken ct = default)
    {
        ProcessResult result = await RunAsync(YtDlpArguments.BuildVersionArguments(), null, null, null, ct);
        result.EnsureSuccess();
        return result.StandardOutput.Trim();
    }

    public async Task<YtDlpVideoInfo> FetchInfoAsync(
        string url, string? ffmpegLocation, string? extraArguments, CancellationToken ct = default)
    {
        ProcessResult result = await RunAsync(
            YtDlpArguments.WithDefaults(YtDlpArguments.BuildInfoArguments(url, ffmpegLocation, extraArguments), JsRuntime), ffmpegLocation, null, null, ct);
        result.EnsureSuccess();

        string json = result.StandardOutput.Trim();
        if (json.Length == 0)
        {
            throw new YtDlpException(Strings.NoVideoInfoReturned, result.ExitCode, result.StandardError);
        }

        return YtDlpVideoInfo.Parse(json);
    }

    public async Task<IReadOnlyList<YtDlpSearchResult>> SearchAsync(
        SearchProvider provider, string query, int count,
        string? ffmpegLocation, string? extraArguments, CancellationToken ct = default)
    {
        ProcessResult result = await RunAsync(
            YtDlpArguments.WithDefaults(
                YtDlpArguments.BuildSearchArguments(provider, query, count, ffmpegLocation, extraArguments), JsRuntime),
            ffmpegLocation, null, null, ct);
        IReadOnlyList<YtDlpSearchResult> results = ParseSearchOutput(
            result.ExitCode, result.StandardOutput, result.StandardError);
        if (result.ExitCode != 0)
        {
            _logger.LogWarning("yt-dlp returned partial search results: {StandardError}", result.StandardError.Trim());
        }

        return results;
    }

    internal static IReadOnlyList<YtDlpSearchResult> ParseSearchOutput(int exitCode, string standardOutput, string standardError)
    {
        var result = new ProcessResult(exitCode, standardOutput, standardError);
        string json = standardOutput.Trim();
        if (json.Length == 0 || json == "null")
        {
            result.EnsureSuccess();
            throw new YtDlpException(Strings.NoSearchResultsReturned, exitCode, standardError);
        }

        IReadOnlyList<YtDlpSearchResult> results;
        try
        {
            results = YtDlpSearchResult.ParseList(json);
        }
        catch (JsonException) when (exitCode != 0)
        {
            result.EnsureSuccess();
            throw;
        }

        // A failed entry leaves null in the playlist and a nonzero exit code, even when other
        // entries succeeded. Keep those hits, but preserve the error if no usable videos remain.
        if (results.Count == 0) result.EnsureSuccess();
        return results;
    }

    // Returns the final paths of every file yt-dlp produced (one per video).
    public async Task<IReadOnlyList<string>> DownloadAsync(
        YtDlpDownloadRequest request,
        Action<YtDlpOutputEvent>? onEvent,
        Action<string>? onLog,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(request.OutputDirectory);

        var files = new List<string>();

        void HandleLine(string line)
        {
            YtDlpOutputEvent? ev = YtDlpProgressParser.Parse(line);
            if (ev is OutputFileEvent file)
            {
                lock (files) files.Add(file.FilePath);
            }

            if (ev != null)
            {
                onEvent?.Invoke(ev);
            }
            else
            {
                onLog?.Invoke(line);
            }
        }

        // --print implies --quiet, and in quiet mode yt-dlp writes post-processor progress (and other
        // screen output) to stderr while download progress and --print go to stdout. Parse both.
        IReadOnlyList<string> arguments = YtDlpArguments.BuildDownloadArguments(request);
        Task<ProcessResult> Attempt(string? youTubeClients) => RunAsync(
            YtDlpArguments.WithDefaults(arguments, JsRuntime, youTubeClients),
            request.FFmpegLocation,
            HandleLine,
            HandleLine,
            ct);

        ProcessResult result = await Attempt(null);

        // YouTube refuses some of the URLs it hands out with 403, and yt-dlp does not retry that itself. Extracting
        // again gives new URLs: first from other clients, then once more from the default ones, as the others may
        // lack a format that was picked.
        bool hasFiles;
        lock (files) hasFiles = files.Count > 0;
        if (IsForbidden(result) && !hasFiles && YtDlpArguments.IsYouTubeUrl(request.Url))
        {
            // The warning alone is not enough to tell, as `--no-warnings` hides it.
            bool hasJsRuntime = YtDlpArguments.EnablesJsRuntime(YtDlpArguments.WithDefaults(arguments, JsRuntime))
                                && !result.StandardError.Contains("No supported JavaScript runtime", StringComparison.Ordinal);
            string?[] retries = [YtDlpArguments.GetFallbackYouTubeClients(hasJsRuntime), null];
            foreach (string? clients in retries)
            {
                _logger.LogWarning("YouTube answered 403; retrying with clients {Clients}", clients ?? "default");
                onLog?.Invoke(Strings.RetryingForbidden);
                ProcessResult retry = await Attempt(clients);
                if (retry.ExitCode == 0 || IsForbidden(retry))
                {
                    result = retry;
                }

                if (retry.ExitCode == 0) break;
            }
        }

        if (result.ExitCode != 0
            && request.FFmpegLocation == null
            && result.StandardError.Contains("Requested format is not available", StringComparison.Ordinal))
        {
            // Without ffmpeg only single-file formats are requested, and YouTube now mostly serves video
            // and audio separately, so yt-dlp's own message would not tell the user what to do.
            throw new YtDlpException(
                Strings.FFmpegRequired,
                result.ExitCode,
                result.StandardError);
        }

        result.EnsureSuccess();

        string[] reported;
        lock (files)
        {
            if (files.Count == 0)
            {
                throw new YtDlpException(
                    Strings.NoOutputPath, result.ExitCode, result.StandardError);
            }

            // A retry reports again the files that the attempt before it finished.
            reported = files.Distinct().ToArray();
        }

        if (FindMissingOutputError(reported) is { } error)
        {
            throw new YtDlpException(error, result.ExitCode, result.StandardError);
        }

        return reported;
    }

    private static bool IsForbidden(ProcessResult result)
        => result.ExitCode != 0 && result.StandardError.Contains("HTTP Error 403", StringComparison.Ordinal);

    // yt-dlp exits successfully and still prints the merged path when it could not merge (no usable
    // ffmpeg), leaving only the "<name>.fNNN.<ext>" parts. Catch that here instead of reporting success.
    internal static string? FindMissingOutputError(IReadOnlyList<string> files)
    {
        foreach (string file in files)
        {
            if (File.Exists(file)) continue;

            string? directory = Path.GetDirectoryName(file);
            bool hasParts = directory != null
                            && Directory.Exists(directory)
                            && Directory.EnumerateFiles(directory, Path.GetFileNameWithoutExtension(file) + ".f*").Any();

            return hasParts
                ? string.Format(Strings.MergeFailed, Path.GetFileName(file))
                : string.Format(Strings.ReportedFileMissing, file);
        }

        return null;
    }

    private async Task<ProcessResult> RunAsync(
        IReadOnlyList<string> arguments,
        string? ffmpegLocation,
        Action<string>? onStandardOutputLine,
        Action<string>? onStandardErrorLine,
        CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo(ExecutablePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // `--encoding utf-8` (added to every command line) is what fixes the pipe encoding; these only
        // help a plain Python install, since the frozen release builds may ignore PYTHON* variables.
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        startInfo.Environment["PYTHONUTF8"] = "1";
        YtDlpLocator.ApplyFFmpegEnvironment(startInfo, ffmpegLocation);

        _logger.LogInformation("Running yt-dlp: {Arguments}", string.Join(' ', arguments));

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException(string.Format(Strings.CannotStartYtDlp, ExecutablePath));
        }

        var standardOutput = new StringBuilder();
        var standardError = new StringBuilder();

        Task stdoutTask = PumpAsync(process.StandardOutput, line =>
        {
            if (onStandardOutputLine != null)
            {
                onStandardOutputLine(line);
            }
            else
            {
                lock (standardOutput) standardOutput.AppendLine(line);
            }
        });
        Task stderrTask = PumpAsync(process.StandardError, line =>
        {
            lock (standardError) standardError.AppendLine(line);
            onStandardErrorLine?.Invoke(line);
        });

        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        finally
        {
            // Drain the pipes after exit (or kill) so the readers observe EOF and finish.
            await Task.WhenAll(stdoutTask, stderrTask);
        }

        return new ProcessResult(process.ExitCode, standardOutput.ToString(), standardError.ToString());
    }

    private static async Task PumpAsync(StreamReader reader, Action<string> onLine)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            onLine(line);
        }
    }

    private void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to kill yt-dlp process");
        }
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
    {
        public void EnsureSuccess()
        {
            if (ExitCode == 0) return;

            throw new YtDlpException(BuildMessage(), ExitCode, StandardError);
        }

        private string BuildMessage()
        {
            string[] lines = StandardError
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            string? error = lines.LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal))
                            ?? lines.LastOrDefault();
            return error != null
                ? string.Format(Strings.YtDlpExitError, ExitCode, error)
                : string.Format(Strings.YtDlpExitCode, ExitCode);
        }
    }
}
