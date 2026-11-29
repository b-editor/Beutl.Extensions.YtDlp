using Beutl.Editor;
using Beutl.ProjectSystem;

namespace Beutl.Extensions.YtDlp.Services;

// Where downloads for one scene go and where their history is kept. Shared by the tool tab and the MCP tools.
public static class SceneDownloadPaths
{
    // <scene folder>/.beutl/yt-dlp-history.json, next to Beutl's own per-scene view state.
    public static string GetHistoryPath(Scene scene)
    {
        string sceneDirectory = scene.Uri is { } sceneUri
            ? Path.GetDirectoryName(sceneUri.LocalPath) ?? Directory.GetCurrentDirectory()
            : Directory.GetCurrentDirectory();
        return Path.Combine(sceneDirectory, EditorConstants.BeutlFolder, DownloadHistoryStore.FileName);
    }

    // <project folder>/resources/yt-dlp, used when no output folder is configured.
    public static string GetDefaultOutputDirectory(Scene scene)
    {
        string? projectDirectory = scene.FindHierarchicalParent<Project>() is { Uri: { } projectUri }
            ? Path.GetDirectoryName(projectUri.LocalPath)
            : scene.Uri is { } sceneUri ? Path.GetDirectoryName(sceneUri.LocalPath) : null;

        return Path.Combine(projectDirectory ?? Directory.GetCurrentDirectory(), "resources", "yt-dlp");
    }

    // A configured folder may contain environment variables such as %USERPROFILE%.
    public static string? ResolveConfiguredDirectory(string? configured)
    {
        string? trimmed = configured?.Trim();
        return string.IsNullOrEmpty(trimmed)
            ? null
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(trimmed));
    }
}
