using System.Text.Json;
using System.Text.Json.Nodes;
using Beutl.Editor.Services;
using Beutl.Extensibility;
using Beutl.Extensions.YtDlp.Models;
using Beutl.Extensions.YtDlp.Resources;
using Beutl.Extensions.YtDlp.Services;
using Beutl.Extensions.YtDlp.Settings;
using Beutl.Extensions.YtDlp.ViewModels;
using Beutl.Logging;
using Beutl.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Beutl.ProjectSystem;
using Microsoft.Extensions.Logging;

namespace Beutl.Extensions.YtDlp;

// Exposes search, download and history to AI agents through the MCP endpoint Beutl hosts.
// Calls run on the UI thread in a running Beutl and on a thread pool thread in the installed MCP server, which has no editor
// (McpToolCall.EditorContext is null); yt-dlp itself runs as a child process.
[Export]
public sealed partial class YtDlpMcpToolExtension : McpToolExtension
{
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim s_installLock = new(1, 1);

    private readonly ILogger _logger = Log.CreateLogger<YtDlpMcpToolExtension>();
    private readonly YtDlpEnvironment? _environment;
    private readonly Lock _fallbackGate = new();
    private YtDlpEnvironment? _fallbackEnvironment;

    public YtDlpMcpToolExtension()
    {
    }

    internal YtDlpMcpToolExtension(YtDlpEnvironment environment)
    {
        _environment = environment;
    }

    public override string Name => "yt-dlp MCP Tools";

    public override string DisplayName => Strings.McpToolsName;

    public override string Capabilities
        => "Search YouTube, SoundCloud, Niconico and Bilibili, and download videos or audio with yt-dlp. A download can be added to the timeline when a Beutl editor is attached.";

    public override IReadOnlyList<McpToolDefinition> Tools { get; } = CreateTools();

    // Extensions in one package load together, so YtDlpExtension normally provides the environment.
    private YtDlpEnvironment Environment
        => _environment ?? YtDlpExtension.Current?.Environment
            ?? GetFallbackEnvironment();

    // Without YtDlpExtension (the installed MCP server loads only the tool extensions) nothing restores the settings the
    // editor saved for it, so they are read from the profile here. Calls run on several threads there, so the environment is
    // created once.
    private YtDlpEnvironment GetFallbackEnvironment()
    {
        lock (_fallbackGate)
        {
            return _fallbackEnvironment ??= new YtDlpEnvironment(RestoreSavedSettings());
        }
    }

    private YtDlpSettings RestoreSavedSettings()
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
            _logger.LogWarning(ex, "Could not read the saved yt-dlp settings; the defaults are used");
        }

        return settings;
    }

    // Not Settings: that would hide Extension.Settings and show a second settings page.
    private YtDlpSettings DownloaderSettings => Environment.Settings;

    public override async ValueTask<McpToolResult> InvokeAsync(McpToolCall call, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return call.Name switch
            {
                StatusTool => await GetStatusAsync(call, cancellationToken),
                InstallTool => await InstallAsync(cancellationToken),
                SearchTool => await SearchAsync(call.Arguments, cancellationToken),
                GetInfoTool => await GetInfoAsync(call.Arguments, cancellationToken),
                DownloadTool => await DownloadAsync(call, cancellationToken),
                ListHistoryTool => ListHistory(call),
                _ => McpToolResult.Error($"Unknown yt-dlp tool: {call.Name}"),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or YtDlpException or HttpRequestException)
        {
            _logger.LogWarning(ex, "yt-dlp MCP tool {Tool} failed", call.Name);
            return McpToolResult.Error(ex.Message);
        }
    }

    private async Task<McpToolResult> GetStatusAsync(McpToolCall call, CancellationToken cancellationToken)
    {
        YtDlpEnvironment environment = Environment;
        if (!environment.HasChecked.Value || GetBool(call.Arguments, "refresh") == true)
            await environment.RefreshAsync(cancellationToken);

        Scene? scene = GetScene(call.EditorContext);
        return Json(new
        {
            available = environment.IsAvailable.Value,
            version = environment.Version.Value,
            executablePath = environment.ExecutablePath.Value,
            installDirectory = YtDlpLocator.InstallDirectory,
            isSlowBuild = environment.IsSlowBuild.Value,
            ffmpegAvailable = environment.FFmpegLocation.Value != null,
            ffmpegLocation = environment.FFmpegLocation.Value,
            defaultPreset = ToName(GetDefaultPreset()),
            searchResultCount = DownloaderSettings.SearchResultCount.Value,
            sceneOpen = scene != null,
            outputDirectory = call.EditorContext is { } editor && scene != null
                ? ResolveOutputDirectory(editor, scene)
                : SceneDownloadPaths.ResolveConfiguredDirectory(DownloaderSettings.OutputDirectory.Value),
            materialsDirectory = DownloadDestinations.GetMaterialsDirectory(),
        });
    }

    private async Task<McpToolResult> InstallAsync(CancellationToken cancellationToken)
    {
        if (!await s_installLock.WaitAsync(0, cancellationToken))
            return McpToolResult.Error("yt-dlp is already being installed.");

        try
        {
            var installer = new YtDlpInstaller();
            await installer.InstallAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (installer.InstalledVersion.Value is not { } version)
                return McpToolResult.Error(installer.Error.Value is { Length: > 0 } error ? error : Strings.InstallFailed);

            // Re-resolve so open tool tabs pick up the new binary and version.
            await Environment.RefreshAsync(CancellationToken.None);
            return Json(new
            {
                version,
                executablePath = Environment.ExecutablePath.Value,
                ffmpegAvailable = Environment.FFmpegLocation.Value != null,
            });
        }
        finally
        {
            s_installLock.Release();
        }
    }

    private async Task<McpToolResult> SearchAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string query = GetString(arguments, "query")?.Trim() ?? "";
        if (query.Length == 0) throw new ArgumentException("Enter a search query.");
        SearchProvider provider = GetString(arguments, "provider") switch
        {
            null or "youtube" => SearchProvider.YouTube,
            "soundcloud" => SearchProvider.SoundCloud,
            "niconico" => SearchProvider.Niconico,
            "bilibili" => SearchProvider.Bilibili,
            var other => throw new ArgumentException($"Unknown search provider '{other}'."),
        };
        int count = Math.Clamp(GetInt(arguments, "count") ?? DownloaderSettings.SearchResultCount.Value,
            SearchProviders.MinResultCount, SearchProviders.MaxResultCount);

        IReadOnlyList<YtDlpSearchResult> results;
        if (provider == SearchProvider.Niconico)
        {
            // Niconico is searched through its snapshot API, which does not need yt-dlp.
            results = await NiconicoSearch.SearchAsync(query, count, DownloaderSettings.ExtraArguments.Value, cancellationToken);
        }
        else
        {
            if (await GetRunnerAsync(cancellationToken) is not { } runner) return MissingYtDlp();
            results = await runner.SearchAsync(provider, query, count,
                Environment.FFmpegLocation.Value, DownloaderSettings.ExtraArguments.Value, cancellationToken);
        }

        return Json(new
        {
            provider = ToName(provider),
            results = results.Select(result => new
            {
                url = result.Url,
                title = result.Title,
                uploader = result.Uploader,
                durationSeconds = result.Duration?.TotalSeconds,
                viewCount = result.ViewCount,
                isLive = result.IsLive,
                thumbnailUrl = result.ThumbnailUrl,
                id = result.Id,
            }).ToArray(),
        });
    }

    private async Task<McpToolResult> GetInfoAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string url = GetVideoUrl(arguments);
        bool allFormats = GetBool(arguments, "allFormats") ?? false;
        if (await GetRunnerAsync(cancellationToken) is not { } runner) return MissingYtDlp();

        YtDlpVideoInfo info = await FetchVideoInfoAsync(runner, url, cancellationToken);
        IReadOnlyList<YtDlpFormat> formats = allFormats ? info.Formats : FormatCatalog.Summarize(info.Formats);
        return Json(new
        {
            url = string.IsNullOrEmpty(info.WebpageUrl) ? url : info.WebpageUrl,
            title = info.Title,
            uploader = info.Uploader,
            site = info.Extractor,
            durationSeconds = info.Duration?.TotalSeconds,
            isLive = info.IsLive,
            thumbnailUrl = info.Thumbnail,
            ffmpegAvailable = Environment.FFmpegLocation.Value != null,
            formats = formats.Select(format => new
            {
                formatId = format.FormatId,
                ext = format.Ext,
                hasVideo = format.HasVideo,
                hasAudio = format.HasAudio,
                width = format.Width,
                height = format.Height,
                fps = format.Fps,
                videoCodec = format.HasVideo ? format.VCodec : null,
                audioCodec = format.HasAudio ? format.ACodec : null,
                bitrateKbps = format.Tbr,
                fileSize = format.FileSize,
                note = format.FormatNote,
            }).ToArray(),
        });
    }

    private async Task<McpToolResult> DownloadAsync(McpToolCall call, CancellationToken cancellationToken)
    {
        JsonElement arguments = call.Arguments;
        string url = GetVideoUrl(arguments);
        string? formatId = GetString(arguments, "formatId");
        FormatPreset preset = GetString(arguments, "preset") switch
        {
            null => GetDefaultPreset(),
            "best" => FormatPreset.Best,
            "upTo1080p" => FormatPreset.UpTo1080p,
            "upTo720p" => FormatPreset.UpTo720p,
            "audioOnly" => FormatPreset.AudioOnly,
            var other => throw new ArgumentException($"Unknown preset '{other}'."),
        };
        DownloadDestination destination = GetString(arguments, "destination") switch
        {
            null or "outputFolder" => DownloadDestination.OutputDirectory,
            "materials" => DownloadDestination.Materials,
            var other => throw new ArgumentException($"Unknown destination '{other}'."),
        };
        string? customDirectory = GetString(arguments, "outputDirectory");
        bool addToTimeline = GetBool(arguments, "addToTimeline") ?? true;
        double? startSeconds = GetDouble(arguments, "startSeconds");
        int layer = GetInt(arguments, "layer") ?? 0;
        if (startSeconds is { } seconds && (!double.IsFinite(seconds) || seconds < 0))
            throw new ArgumentException("startSeconds must be a non-negative number.");
        if (layer is < 0 or > LayerFinder.MaxLayer)
            throw new ArgumentException($"layer must be between 0 and {LayerFinder.MaxLayer}.");

        // Everything that depends on the editor is resolved before the first await: the tab may close
        // while yt-dlp runs.
        IEditorContext? editor = call.EditorContext;
        Scene? scene = GetScene(editor);
        if (addToTimeline && (editor == null || scene == null))
        {
            throw new InvalidOperationException(editor == null
                ? "No Beutl editor is attached to this call, so the download cannot be added to the timeline. Call the tool through a running Beutl (pass its instanceId), or set addToTimeline to false."
                : "Open a scene in Beutl to add the download to the timeline, or set addToTimeline to false.");
        }

        string outputDirectory;
        DownloadHistoryStore? history;
        if (customDirectory != null)
        {
            if (destination == DownloadDestination.Materials)
                throw new ArgumentException("outputDirectory cannot be combined with destination materials.");
            if (!Path.IsPathFullyQualified(customDirectory))
                throw new ArgumentException("outputDirectory must be an absolute path.");
            outputDirectory = Path.GetFullPath(customDirectory);
            // An agent may only choose among the folders the user already writes downloads to.
            string[] roots = GetAllowedRoots(editor, scene);
            if (!roots.Any(root => SceneDownloadPaths.IsWithin(outputDirectory, root)))
            {
                throw new ArgumentException(
                    $"outputDirectory must be inside one of these folders: {string.Join(", ", roots)}");
            }
            history = scene != null ? DownloadHistoryStore.ForPath(SceneDownloadPaths.GetHistoryPath(scene)) : null;
        }
        else if (destination == DownloadDestination.Materials)
        {
            outputDirectory = DownloadDestinations.GetMaterialsDirectory();
            history = DownloadHistoryStore.Materials;
        }
        else if (editor != null && scene != null)
        {
            outputDirectory = ResolveOutputDirectory(editor, scene);
            history = DownloadHistoryStore.ForPath(SceneDownloadPaths.GetHistoryPath(scene));
        }
        else
        {
            outputDirectory = SceneDownloadPaths.ResolveConfiguredDirectory(DownloaderSettings.OutputDirectory.Value)
                ?? throw new InvalidOperationException(
                    "No scene is open, so the project's output folder is unknown. Open a scene in Beutl, pass outputDirectory, or use destination materials.");
            history = null;
        }

        MediaTime start = startSeconds is { } s
            ? MediaTime.FromSeconds(s)
            : addToTimeline ? editor!.GetRequiredService<IEditorClock>().CurrentTime.Value : MediaTime.Zero;

        if (await GetRunnerAsync(cancellationToken) is not { } runner) return MissingYtDlp();

        YtDlpVideoInfo info = await FetchVideoInfoAsync(runner, url, cancellationToken);
        YtDlpFormat? format = null;
        if (formatId != null)
        {
            format = info.Formats.FirstOrDefault(f => f.FormatId == formatId)
                ?? throw new ArgumentException($"Format '{formatId}' is not available for this video. Call {Listed(GetInfoTool)} for its formats.");
        }

        (FormatPreset resolvedPreset, string? customArguments) = YtDlpArguments.ResolveFormat(preset, null, format);
        var request = new YtDlpDownloadRequest(
            Url: url,
            OutputDirectory: outputDirectory,
            Preset: resolvedPreset,
            CustomArguments: customArguments,
            FFmpegLocation: Environment.FFmpegLocation.Value,
            ExtraArguments: DownloaderSettings.ExtraArguments.Value);
        var warnings = new List<string>();
        if (request.FFmpegLocation == null && format == null)
            warnings.Add("FFmpeg was not found, so yt-dlp picked a single-file format, which can be lower quality.");

        IReadOnlyList<string> files = await runner.DownloadAsync(request, null, null, cancellationToken);

        string pageUrl = string.IsNullOrEmpty(info.WebpageUrl) ? url : info.WebpageUrl;
        string title = string.IsNullOrWhiteSpace(info.Title) ? pageUrl : info.Title;
        var downloads = new List<object>();
        foreach (string file in files)
        {
            var historyItem = new DownloadHistoryItem(title, file, info.Duration, pageUrl, DateTimeOffset.Now);
            history?.Add(historyItem);

            object? element = null;
            if (addToTimeline)
            {
                element = await AddToTimelineAsync(editor!, scene!, historyItem, start, layer, warnings, cancellationToken);
            }

            downloads.Add(new { filePath = file, timeline = element });
        }

        return Json(new
        {
            title,
            url = pageUrl,
            durationSeconds = info.Duration?.TotalSeconds,
            outputDirectory,
            history = history == null ? null : ReferenceEquals(history, DownloadHistoryStore.Materials) ? "materials" : "scene",
            files = downloads,
            warnings,
        });
    }

    private async Task<object?> AddToTimelineAsync(
        IEditorContext editor, Scene scene, DownloadHistoryItem item, MediaTime start, int layer,
        List<string> warnings, CancellationToken cancellationToken)
    {
        // The download kept the call waiting, so the editor may have been closed in the meantime.
        if (GetScene(editor) != scene)
        {
            warnings.Add($"The scene was closed before {item.FileName} could be added to the timeline.");
            return null;
        }

        TimelinePlacement placement = await TimelineImporter.AddAsync(
            editor, scene, item.FilePath, item.Duration, start, layer, cancellationToken);
        if (placement.Result.Failure is { } failure)
        {
            _logger.LogError(failure.Exception, "Failed to add the downloaded file to the timeline: {Message}", failure.Message);
            warnings.Add($"{item.FileName} was downloaded but could not be added to the timeline: {failure.Message}");
            return null;
        }

        return new
        {
            sceneId = scene.Id.Value,
            startSeconds = placement.Start.ToTimeSpan().TotalSeconds,
            lengthSeconds = placement.Length.ToTimeSpan().TotalSeconds,
            layer = placement.Layer,
            elements = placement.Result.Elements.Select(element => new
            {
                elementId = element.Id.Value,
                layer = element.ZIndex.Value,
            }).ToArray(),
        };
    }

    private McpToolResult ListHistory(McpToolCall call)
    {
        int limit = Math.Clamp(GetInt(call.Arguments, "limit") ?? 50, 1, DownloadHistoryStore.MaxEntries);
        Scene? scene = GetScene(call.EditorContext);
        return Json(new
        {
            sceneHistory = scene != null ? Describe(DownloadHistoryStore.ForPath(SceneDownloadPaths.GetHistoryPath(scene))) : null,
            materialsHistory = Describe(DownloadHistoryStore.Materials),
        });

        object[] Describe(DownloadHistoryStore store)
        {
            return store.Newest(limit).Select(item => (object)new
            {
                title = item.Title,
                filePath = item.FilePath,
                url = item.Url,
                durationSeconds = item.Duration?.TotalSeconds,
                downloadedAt = item.DownloadedAt,
                fileExists = File.Exists(item.FilePath),
            }).ToArray();
        }
    }

    private async Task<YtDlpRunner?> GetRunnerAsync(CancellationToken cancellationToken)
    {
        if (!Environment.HasChecked.Value) await Environment.RefreshAsync(cancellationToken);
        return Environment.CreateRunner();
    }

    // Only single videos are supported. One playlist entry suffices to identify a playlist.
    private async Task<YtDlpVideoInfo> FetchVideoInfoAsync(YtDlpRunner runner, string url, CancellationToken cancellationToken)
    {
        YtDlpVideoInfo info = await runner.FetchInfoAsync(url, Environment.FFmpegLocation.Value,
            $"{DownloaderSettings.ExtraArguments.Value} --playlist-end 1", cancellationToken);
        if (info.IsPlaylist)
            throw new InvalidOperationException("This URL is a playlist. Pass the URL of a single video; playlists are not supported.");
        return info;
    }

    // The output folder the yt-dlp tab of this editor shows, so agent downloads land next to the user's.
    private string ResolveOutputDirectory(IEditorContext editor, Scene scene)
    {
        return editor.FindToolTab<YtDlpTabViewModel>()?.ResolveOutputDirectory()
            ?? SceneDownloadPaths.ResolveConfiguredDirectory(DownloaderSettings.OutputDirectory.Value)
            ?? SceneDownloadPaths.GetDefaultOutputDirectory(scene);
    }

    // The project folder, the output folder and the materials folder.
    private string[] GetAllowedRoots(IEditorContext? editor, Scene? scene)
    {
        var roots = new List<string>();
        if (editor != null && scene != null)
        {
            if (SceneDownloadPaths.GetProjectDirectory(scene) is { } project) roots.Add(project);
            roots.Add(ResolveOutputDirectory(editor, scene));
        }
        else if (SceneDownloadPaths.ResolveConfiguredDirectory(DownloaderSettings.OutputDirectory.Value) is { } configured)
        {
            roots.Add(configured);
        }

        roots.Add(DownloadDestinations.GetMaterialsDirectory());
        return roots.Distinct().ToArray();
    }

    private FormatPreset GetDefaultPreset()
    {
        // Custom arguments are set per tab, so a custom default falls back to the best quality.
        FormatPreset preset = DownloaderSettings.DefaultPreset.Value;
        return preset == FormatPreset.Custom ? FormatPreset.Best : preset;
    }

    private static Scene? GetScene(IEditorContext? editor) => editor?.GetService(typeof(Scene)) as Scene;

    private static McpToolResult MissingYtDlp()
        => McpToolResult.Error($"yt-dlp was not found. Call {Listed(InstallTool)} to install it, or set its path in the extension settings.");

    // yt-dlp also accepts search prefixes and local paths; agents may only pass web pages.
    private static string GetVideoUrl(JsonElement arguments)
    {
        string text = GetString(arguments, "url")?.Trim() ?? "";
        if (!UrlDetector.IsUrl(text)
            || !Uri.TryCreate(UrlDetector.Normalize(text), UriKind.Absolute, out Uri? uri)
            || uri.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException("url must be an http or https URL of a video page.");
        }

        return uri.AbsoluteUri;
    }

    private static string ToName(FormatPreset preset) => preset switch
    {
        FormatPreset.UpTo1080p => "upTo1080p",
        FormatPreset.UpTo720p => "upTo720p",
        FormatPreset.AudioOnly => "audioOnly",
        _ => "best",
    };

    private static string ToName(SearchProvider provider) => provider.ToString().ToLowerInvariant();

    private static string? GetString(JsonElement arguments, string name)
        => TryGet(arguments, name, JsonValueKind.String, "a string") is { } value ? value.GetString() : null;

    private static bool? GetBool(JsonElement arguments, string name)
    {
        if (!arguments.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ArgumentException($"{name} must be a boolean."),
        };
    }

    private static int? GetInt(JsonElement arguments, string name)
        => TryGet(arguments, name, JsonValueKind.Number, "an integer") is { } value
            ? value.TryGetInt32(out int result) ? result : throw new ArgumentException($"{name} must be an integer.")
            : null;

    private static double? GetDouble(JsonElement arguments, string name)
        => TryGet(arguments, name, JsonValueKind.Number, "a number")?.GetDouble();

    private static JsonElement? TryGet(JsonElement arguments, string name, JsonValueKind kind, string description)
    {
        if (!arguments.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != kind) throw new ArgumentException($"{name} must be {description}.");
        return value;
    }

    private static McpToolResult Json<T>(T value) => McpToolResult.Json(JsonSerializer.SerializeToElement(value, s_json));
}
