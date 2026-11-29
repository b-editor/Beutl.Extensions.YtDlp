using Beutl.Editor.Services;
using Beutl.Extensibility;
using Beutl.ProjectSystem;
using Microsoft.Extensions.DependencyInjection;

namespace Beutl.Extensions.YtDlp.Services;

public sealed record TimelinePlacement(MediaTime Start, MediaTime Length, int Layer, ElementAddResult Result);

// Adds a downloaded file to the scene as Beutl's own file import does. Shared by the tool tab and the MCP tools.
public static class TimelineImporter
{
    private static readonly string[] s_audioExtensions =
        [".m4a", ".mp3", ".aac", ".opus", ".ogg", ".oga", ".wav", ".flac", ".wma"];

    public static bool IsAudioFile(string filePath)
        => s_audioExtensions.Contains(Path.GetExtension(filePath), StringComparer.OrdinalIgnoreCase);

    // Places the file at the lowest free layer at or above minLayer. Files without a known
    // duration get five seconds, like an image.
    public static async Task<TimelinePlacement> AddAsync(
        IEditorContext editor, Scene scene, string filePath, TimeSpan? duration, MediaTime start, int minLayer,
        CancellationToken cancellationToken)
    {
        var adder = editor.GetRequiredService<IElementAdder>();
        MediaTime length = duration is { } d && d > TimeSpan.Zero
            ? MediaTime.FromTimeSpan(d)
            : MediaTime.FromSeconds(5);

        // A video import also creates an audio companion on the next layer, so reserve two layers.
        int layer = LayerFinder.FindFreeLayer(scene, start, length, IsAudioFile(filePath) ? 1 : 2, minLayer);

        ElementAddResult result = await adder.AddAsync(
            [new ElementDescription(start, length, layer, new ElementSource.File(filePath))],
            cancellationToken);
        return new TimelinePlacement(start, length, layer, result);
    }
}
