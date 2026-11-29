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

    // The folder of the project file, or of the scene file when the scene has no project.
    public static string? GetProjectDirectory(Scene scene)
    {
        return scene.FindHierarchicalParent<Project>() is { Uri: { } projectUri }
            ? Path.GetDirectoryName(projectUri.LocalPath)
            : scene.Uri is { } sceneUri ? Path.GetDirectoryName(sceneUri.LocalPath) : null;
    }

    // <project folder>/resources/yt-dlp, used when no output folder is configured.
    public static string GetDefaultOutputDirectory(Scene scene)
    {
        return Path.Combine(GetProjectDirectory(scene) ?? Directory.GetCurrentDirectory(), "resources", "yt-dlp");
    }

    // Whether path is root or lies below it once both are made absolute and their symbolic links are
    // resolved, so neither ".." nor a link inside root can lead out of it.
    public static bool IsWithin(string path, string root)
    {
        string relative = Path.GetRelativePath(ResolveRealPath(root), ResolveRealPath(path));
        return relative == "."
               || !(relative == ".."
                    || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
                    || Path.IsPathRooted(relative));
    }

    // Path.GetFullPath with every existing link along the path replaced by its final target. Parts that
    // do not exist yet are kept as they are; yt-dlp creates them as plain folders.
    internal static string ResolveRealPath(string path, int depth = 0)
    {
        string full = Path.GetFullPath(path);
        if (depth > 32) throw new IOException($"Too many levels of symbolic links in '{path}'.");

        string root = Path.GetPathRoot(full) ?? "";
        string current = root;
        string[] parts = full[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string next = Path.Combine(current, parts[i]);
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            if (info.Exists && info.LinkTarget != null
                && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                // The target's own parent folders may be links too.
                return ResolveRealPath(Path.Combine([target.FullName, .. parts[(i + 1)..]]), depth + 1);
            }

            current = next;
        }

        return current;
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
