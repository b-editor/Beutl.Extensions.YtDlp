using System.Text.Json;
using System.Text.Json.Nodes;
using Beutl.Extensions.YtDlp.Settings;
using Beutl.Logging;
using Beutl.Serialization;
using Microsoft.Extensions.Logging;
using Reactive.Bindings;

namespace Beutl.Extensions.YtDlp.Services;

// Shared, observable view of where yt-dlp/ffmpeg live and which yt-dlp version is installed.
public sealed class YtDlpEnvironment(YtDlpSettings settings)
{
    private static readonly ILogger s_logger = Log.CreateLogger<YtDlpEnvironment>();
    private static readonly Lazy<YtDlpEnvironment> s_fallback = new(() => new YtDlpEnvironment(RestoreSavedSettings()));
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private JsRuntime? _jsRuntime;

    // The one that the extensions of this package share. Without YtDlpExtension (the installed MCP server loads only the tools and
    // what they install) nothing restores the settings the editor saved for it, so they are read from the profile here.
    public static YtDlpEnvironment Current => YtDlpExtension.Current?.Environment ?? s_fallback.Value;

    public YtDlpSettings Settings { get; } = settings;

    public ReactiveProperty<string?> ExecutablePath { get; } = new();

    public ReactiveProperty<string?> FFmpegLocation { get; } = new();

    public ReactiveProperty<string?> Version { get; } = new();

    public ReactiveProperty<bool> IsAvailable { get; } = new();

    // True when the extension-managed install is the single-file build (slow to start).
    public ReactiveProperty<bool> IsSlowBuild { get; } = new();

    public JsRuntime? JsRuntime => _jsRuntime;

    // True when installing yt-dlp again would bring the JavaScript runtime that YouTube needs.
    public ReactiveProperty<bool> CanAddJsRuntime { get; } = new();

    public ReactiveProperty<bool> IsRefreshing { get; } = new();

    // False until the first detection has finished; lets the UI avoid showing "not found" while
    // `yt-dlp --version` is still running.
    public ReactiveProperty<bool> HasChecked { get; } = new();

    public Task RefreshAsync(CancellationToken ct = default)
    {
        return Task.Run(async () =>
        {
            await _refreshLock.WaitAsync(ct);
            IsRefreshing.Value = true;
            try
            {
                string? executable = YtDlpLocator.ResolveExecutable(Settings.ExecutablePath.Value);
                string? ffmpeg = YtDlpLocator.ResolveFFmpegLocation(Settings.FFmpegPath.Value);
                string? version = null;
                JsRuntime? jsRuntime = null;

                if (executable != null)
                {
                    try
                    {
                        version = await new YtDlpRunner(executable).GetVersionAsync(ct);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // A binary that cannot report its version is treated as unavailable.
                        s_logger.LogWarning(ex, "yt-dlp at {Path} could not be executed", executable);
                        executable = null;
                    }
                }

                bool usesJsRuntime = executable != null && Services.JsRuntime.IsSupportedBy(version);
                if (usesJsRuntime)
                {
                    jsRuntime = Services.JsRuntime.Resolve();
                }

                _jsRuntime = jsRuntime;
                CanAddJsRuntime.Value = usesJsRuntime
                                        && jsRuntime == null
                                        && string.IsNullOrWhiteSpace(Settings.ExecutablePath.Value)
                                        && YtDlpReleaseAssets.GetAssetName() != null
                                        && YtDlpReleaseAssets.GetDenoAssetName() != null;
                ExecutablePath.Value = executable;
                FFmpegLocation.Value = ffmpeg;
                Version.Value = version;
                IsAvailable.Value = executable != null;
                IsSlowBuild.Value = executable != null
                                    && string.Equals(executable, YtDlpLocator.ManagedExecutablePath, StringComparison.Ordinal)
                                    && !YtDlpLocator.IsUnpackagedBuild(executable);

                s_logger.LogInformation(
                    "yt-dlp: {Executable} ({Version}), ffmpeg: {FFmpeg}, JavaScript runtime: {JsRuntime}",
                    executable ?? "(not found)", version ?? "-", ffmpeg ?? "(PATH)", jsRuntime?.Argument ?? "(not found)");
            }
            finally
            {
                IsRefreshing.Value = false;
                HasChecked.Value = true;
                _refreshLock.Release();
            }
        }, ct);
    }

    public YtDlpRunner? CreateRunner()
    {
        return ExecutablePath.Value is { } path ? new YtDlpRunner(path, _jsRuntime) : null;
    }

    private static YtDlpSettings RestoreSavedSettings()
    {
        var settings = new YtDlpSettings();
        try
        {
            string path = Path.Combine(BeutlEnvironment.GetHomeDirectoryPath(), "extensionsSettings.json");
            if (File.Exists(path)
                && JsonNode.Parse(File.ReadAllText(path)) is JsonObject root
                && root[typeof(YtDlpExtension).FullName!] is JsonObject saved)
            {
                CoreSerializer.PopulateFromJsonObject(settings, saved);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            s_logger.LogWarning(ex, "Could not read the saved yt-dlp settings; the defaults are used");
        }

        return settings;
    }
}
