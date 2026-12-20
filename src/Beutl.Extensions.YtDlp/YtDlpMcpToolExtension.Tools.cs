using System.Text.Json;
using Beutl.Extensibility;

namespace Beutl.Extensions.YtDlp;

public sealed partial class YtDlpMcpToolExtension
{
    // The ID of this package. Beutl lists a tool as "<package ID>.<declared name>", so text that tells an agent to call a
    // tool must use Listed; the handler still receives the declared name.
    internal const string PackageId = "Beutl.Extensions.YtDlp";

    internal const string StatusTool = "ytdlp_get_status";
    internal const string InstallTool = "ytdlp_install";
    internal const string SearchTool = "ytdlp_search";
    internal const string GetInfoTool = "ytdlp_get_info";
    internal const string DownloadTool = "ytdlp_download";
    internal const string ListHistoryTool = "ytdlp_list_history";

    internal static string Listed(string declaredName) => $"{PackageId}.{declaredName}";

    private static IReadOnlyList<McpToolDefinition> CreateTools() => Array.AsReadOnly<McpToolDefinition>(
    [
        new(StatusTool, "Reports whether yt-dlp and FFmpeg are available, the yt-dlp version, and where downloads to the output folder and the materials folder are saved for the current scene (for a call from a Beutl Agent tab thread, that thread's scene; otherwise the one selected in Beutl). Without FFmpeg, video and audio cannot be merged, so downloads fall back to lower-quality single-file formats.", Input("""
            {"refresh":{"type":"boolean","default":false,"description":"Detect yt-dlp and FFmpeg again, for example after installing them outside Beutl."}}
            """, []))
        {
            Title = "yt-dlp status", ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false
        },
        new(InstallTool, $"Installs or updates yt-dlp from its official GitHub releases into Beutl's home folder, verifies its SHA-256 checksum, and returns the installed version. Call it when {Listed(StatusTool)} reports yt-dlp as unavailable. FFmpeg is not installed.", Input("{}", []))
        {
            Title = "Install yt-dlp", ReadOnlyHint = false, DestructiveHint = true, IdempotentHint = false, OpenWorldHint = true
        },
        new(SearchTool, $"Searches a video site by keyword and returns video URLs with titles, uploaders, durations and view counts. Pass a URL to {Listed(DownloadTool)} or {Listed(GetInfoTool)}.", Input("""
            {"query":{"type":"string","minLength":1},
             "provider":{"type":"string","enum":["youtube","soundcloud","niconico","bilibili"],"default":"youtube"},
             "count":{"type":"integer","minimum":1,"maximum":100,"description":"Number of results. Defaults to the count in the extension settings (20 unless changed). Bilibili fetches each result separately and is slower."}}
            """, ["query"]))
        {
            Title = "Search videos", ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = true
        },
        new(GetInfoTool, $"Fetches the title, uploader, duration and available formats of one video on any site yt-dlp supports. Pass a formatId from the result to {Listed(DownloadTool)} to download that format. Playlists are not supported.", Input("""
            {"url":{"type":"string","minLength":1,"description":"http(s) URL of a video page. A URL without a scheme, such as www.youtube.com/watch?v=..., is accepted."},
             "allFormats":{"type":"boolean","default":false,"description":"List every format yt-dlp reports. By default one format per resolution and frame-rate class, plus one per audio container, is listed, choosing the codec that edits best."}}
            """, ["url"]))
        {
            Title = "Get video info", ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = true
        },
        new(DownloadTool, $"Downloads one video or its audio with yt-dlp, records it in the download history shown in the yt-dlp tab (without an open scene, only downloads to materials are recorded), and by default adds it to the current scene (for a call from a Beutl Agent tab thread, that thread's scene; otherwise the one selected in Beutl when the call started). A video becomes a video element with its audio on the next layer; both are placed on the lowest free, unlocked layers at or above layer, and the actual placement and element IDs are returned. Adding supports Undo. Downloads can take minutes; cancel the request to stop yt-dlp. Only download content that its rights holder and the site's terms allow.", Input("""
            {"url":{"type":"string","minLength":1,"description":"http(s) URL of a video page. Playlists are not supported."},
             "preset":{"type":"string","enum":["best","upTo1080p","upTo720p","audioOnly"],"description":"Format preset: best (H.264/MP4 preferred), up to 1080p, up to 720p, or audio only (M4A). Defaults to the preset in the extension settings. Ignored when formatId is given."},
             "formatId":{"type":"string","minLength":1,"description":"A formatId from %GET_INFO%. A video-only format is merged with the best audio."},
             "destination":{"type":"string","enum":["outputFolder","materials"],"default":"outputFolder","description":"outputFolder is the folder set in the yt-dlp tab or the extension settings, or the project's resources/yt-dlp folder. materials is Beutl's shared materials folder (~/.beutl/materials/yt-dlp)."},
             "outputDirectory":{"type":"string","minLength":1,"description":"Absolute folder to save to instead of the output folder. It must be inside the project folder, the output folder or the materials folder (symbolic links are followed). Cannot be combined with destination materials."},
             "addToTimeline":{"type":"boolean","default":true},
             "startSeconds":{"type":"number","minimum":0,"description":"Start time in the scene. Defaults to the playhead at call start."},
             "layer":{"type":"integer","minimum":0,"default":0,"description":"Lowest layer to place on; actual placement is returned."}}
            """, ["url"]))
        {
            Title = "Download video", ReadOnlyHint = false, DestructiveHint = false, IdempotentHint = false, OpenWorldHint = true
        },
        new(ListHistoryTool, "Lists files downloaded with yt-dlp, newest first: the history of the current scene (downloads to its output folder; the current scene is that of the calling thread for a Beutl Agent tab thread, otherwise the one selected in Beutl) and the materials history shared by every project. Entries whose file was moved or deleted are omitted.", Input("""
            {"limit":{"type":"integer","minimum":1,"maximum":200,"default":50,"description":"Maximum entries returned from each history."}}
            """, []))
        {
            Title = "List download history", ReadOnlyHint = true, DestructiveHint = false, IdempotentHint = true, OpenWorldHint = false
        },
    ]);

    private static JsonElement Input(string properties, string[] required)
    {
        string requiredJson = JsonSerializer.Serialize(required);
        // A description may name another tool, which an agent calls by its listed name.
        properties = properties.Replace("%GET_INFO%", Listed(GetInfoTool));
        using JsonDocument document = JsonDocument.Parse(
            $$"""{"type":"object","properties":{{properties}},"required":{{requiredJson}},"additionalProperties":false}""");
        return document.RootElement.Clone();
    }
}
