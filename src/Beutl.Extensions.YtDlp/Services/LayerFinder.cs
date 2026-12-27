using Beutl.ProjectSystem;

namespace Beutl.Extensions.YtDlp.Services;

public readonly record struct OccupiedRange(int ZIndex, MediaTime Start, MediaTime Length)
{
    public MediaTime End => Start + Length;
}

// Picks the lowest layer (at or above minLayer) where a new element (and, for video, its audio companion on the next
// layer) fits without overlapping existing elements, locked layers or locked groups.
public static class LayerFinder
{
    public const int MaxLayer = 10_000;

    public static int FindFreeLayer(Scene scene, MediaTime start, MediaTime length, int requiredLayers = 1, int minLayer = 0)
    {
        return FindFreeLayer(
            scene.Children.SelectMany(GetOccupiedRows),
            scene.IsLayerLocked,
            start,
            length,
            requiredLayers,
            minLayer);
    }

    // An element takes its own row. A locked group takes the rows below it too, as many as its portal holds: what is put
    // there would be in the group and locked with it, and Beutl itself puts nothing into one.
    private static IEnumerable<OccupiedRange> GetOccupiedRows(Element element)
    {
        int held = element.IsLocked.Value
            ? element.Objects.OfType<PortalObject>().Select(portal => portal.Count.Value).DefaultIfEmpty().Max()
            : 0;
        for (int row = 0; row <= Math.Clamp(held, 0, MaxLayer); row++)
        {
            yield return new OccupiedRange(element.ZIndex.Value + row, element.Start.Value, element.Length.Value);
        }
    }

    public static int FindFreeLayer(
        IEnumerable<OccupiedRange> elements,
        Func<int, bool> isLayerLocked,
        MediaTime start,
        MediaTime length,
        int requiredLayers = 1,
        int minLayer = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(requiredLayers, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(minLayer);
        if (length <= MediaTime.Zero) length = new MediaTime(1);

        MediaTime end = start + length;
        var occupied = new HashSet<int>(
            elements
                .Where(e => e.Start < end && start < e.End)
                .Select(e => e.ZIndex));

        for (int z = minLayer; z <= MaxLayer; z++)
        {
            bool free = true;
            for (int i = 0; i < requiredLayers; i++)
            {
                if (occupied.Contains(z + i) || isLayerLocked(z + i))
                {
                    free = false;
                    break;
                }
            }

            if (free) return z;
        }

        return Math.Max(minLayer, MaxLayer + 1);
    }
}
