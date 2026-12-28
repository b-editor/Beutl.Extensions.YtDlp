using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Beutl.Extensions.YtDlp.ViewModels;
using Beutl.Logging;
using Microsoft.Extensions.Logging;

namespace Beutl.Extensions.YtDlp.Services;

// A download history persisted as a JSON file. Two instances are used: the materials history in
// the Beutl home directory, shared by every project, and one per scene inside the scene's
// ".beutl" folder for downloads to the configured output directory. The file is written on every
// change, so closing the tab or Beutl never loses entries. Other processes write it too, so every
// change is applied to what the file holds by then, not to what this process read before.
public sealed class DownloadHistoryStore
{
    public const int MaxEntries = 200;

    public const string FileName = "yt-dlp-history.json";

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly ConcurrentDictionary<string, DownloadHistoryStore> s_stores =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly ILogger _logger = Log.CreateLogger<DownloadHistoryStore>();
    // The installed MCP server calls from several thread pool threads; the editor calls from the UI thread.
    private readonly Lock _gate = new();
    private readonly string _directory;

    public DownloadHistoryStore(string path)
    {
        Path = path;
        _directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
    }

    public string Path { get; }

    // ~/.beutl/yt-dlp-history.json: lives outside ~/.beutl/yt-dlp because the installer replaces that directory.
    public static string MaterialsPath => System.IO.Path.Combine(BeutlEnvironment.GetHomeDirectoryPath(), FileName);

    public static DownloadHistoryStore Materials => ForPath(MaterialsPath);

    // One instance per file so every tab bound to the same scene sees the same collection.
    public static DownloadHistoryStore ForPath(string path)
    {
        return s_stores.GetOrAdd(System.IO.Path.GetFullPath(path), p => new DownloadHistoryStore(p));
    }

    // Newest first. Bind to it from the UI thread only.
    public ObservableCollection<DownloadHistoryItem> Items { get; } = [];

    // Reads the file again. Another process may have changed it, or a rename may have put another one in its place.
    public void Refresh()
    {
        lock (_gate)
        {
            if (!File.Exists(Path))
            {
                Show([]);
                return;
            }

            using FileStream? fileLock = HistoryFileLock.TryAcquire(Path);
            if (Read() is not { } entries) return;

            Show(GetAvailableItems(entries));

            // Up to 1.1.8 entries held an absolute path only, which a rename of the project folder breaks. Converting
            // them can wait for the next time, so it does not risk another process's change by going on without the lock.
            if (fileLock == null) return;
            bool changed = false;
            foreach (HistoryEntry entry in entries.Where(e => e.RelativePath == null && File.Exists(e.FilePath)))
            {
                entry.RelativePath = GetRelativePath(entry.FilePath);
                changed |= entry.RelativePath != null;
            }

            if (changed) Write(entries);
        }
    }

    // The newest entries, copied so that the caller can read them while another thread adds.
    public DownloadHistoryItem[] Newest(int count)
    {
        lock (_gate)
        {
            Refresh();
            return [.. Items.Take(count)];
        }
    }

    public void Add(DownloadHistoryItem item)
    {
        lock (_gate)
        {
            using FileStream? fileLock = LockForChange();
            Save([ToEntry(item), .. ReadForChange()]);
        }
    }

    public bool Remove(DownloadHistoryItem item)
    {
        lock (_gate)
        {
            if (!Items.Any(shown => IsSameEntry(shown, item))) return false;

            using FileStream? fileLock = LockForChange();
            List<HistoryEntry> entries = ReadForChange();
            entries.RemoveAll(entry => IsSameEntry(entry.ToItem(FindFile(entry) ?? entry.FilePath), item));
            Save(entries);
            return true;
        }
    }

    private FileStream? LockForChange()
    {
        try
        {
            Directory.CreateDirectory(_directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Write reports it.
            return null;
        }

        return HistoryFileLock.TryAcquire(Path);
    }

    // What the file holds now, or what was read from it before when it cannot be read.
    private List<HistoryEntry> ReadForChange() => Read() ?? [.. Items.Select(ToEntry)];

    // Newest first. Null when the file cannot be read.
    private List<HistoryEntry>? Read()
    {
        try
        {
            if (!File.Exists(Path)) return [];

            HistoryEntry[]? entries = JsonSerializer.Deserialize<HistoryEntry[]>(File.ReadAllText(Path), s_jsonOptions);
            return [.. (entries ?? []).OrderByDescending(e => e.DownloadedAt).Take(MaxEntries)];
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load the download history from {Path}", Path);
            return null;
        }
    }

    // Entries whose file is not there are left out rather than shown as dead rows. They stay in the file, as the drive may
    // only be disconnected. An entry that is already shown keeps its item, so that the list does not rebuild its row,
    // unless its file is found elsewhere now.
    private List<DownloadHistoryItem> GetAvailableItems(List<HistoryEntry> entries)
    {
        var items = new List<DownloadHistoryItem>();
        foreach (HistoryEntry entry in entries)
        {
            if (FindFile(entry) is not { } file) continue;

            DownloadHistoryItem item = entry.ToItem(file);
            items.Add(Items.FirstOrDefault(shown => shown.FilePath == file && IsSameEntry(shown, item)) ?? item);
        }

        return items;
    }

    // The folder is left out, since one file can be named in more than one way.
    private static bool IsSameEntry(DownloadHistoryItem a, DownloadHistoryItem b)
        => a.DownloadedAt == b.DownloadedAt && a.Title == b.Title && a.Url == b.Url && a.FileName == b.FileName;

    // The relative path comes first: after a rename or a copy of the project, the absolute one can still lead to the
    // folder before. It alone finds a file outside of a project that was moved elsewhere.
    private string? FindFile(HistoryEntry entry)
    {
        if (entry.RelativePath != null
            && System.IO.Path.GetFullPath(entry.RelativePath, _directory) is var file
            && File.Exists(file))
        {
            return file;
        }

        return File.Exists(entry.FilePath) ? entry.FilePath : null;
    }

    // Null for a file on another drive.
    private string? GetRelativePath(string file)
    {
        string relative = System.IO.Path.GetRelativePath(_directory, file);
        return System.IO.Path.IsPathRooted(relative)
            ? null
            : relative.Replace(System.IO.Path.DirectorySeparatorChar, '/');
    }

    private HistoryEntry ToEntry(DownloadHistoryItem item) => HistoryEntry.FromItem(item, GetRelativePath(item.FilePath));

    private void Save(List<HistoryEntry> entries)
    {
        if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);

        Show(GetAvailableItems(entries));
        Write(entries);
    }

    // Changes only the rows that differ.
    private void Show(List<DownloadHistoryItem> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            while (i < Items.Count && !items.Contains(Items[i])) Items.RemoveAt(i);
            if (i == Items.Count || Items[i] != items[i]) Items.Insert(i, items[i]);
        }

        while (Items.Count > items.Count) Items.RemoveAt(Items.Count - 1);
    }

    private void Write(List<HistoryEntry> entries)
    {
        try
        {
            string temp = Path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(entries, s_jsonOptions));
            File.Move(temp, Path, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save the download history to {Path}", Path);
        }
    }

    private sealed class HistoryEntry
    {
        public string Title { get; set; } = "";

        public string FilePath { get; set; } = "";

        // From the folder of the history file, with "/" on every platform.
        public string? RelativePath { get; set; }

        public long? DurationTicks { get; set; }

        public string? Url { get; set; }

        public DateTimeOffset DownloadedAt { get; set; }

        public static HistoryEntry FromItem(DownloadHistoryItem item, string? relativePath) => new()
        {
            Title = item.Title,
            FilePath = item.FilePath,
            RelativePath = relativePath,
            DurationTicks = item.Duration?.Ticks,
            Url = item.Url,
            DownloadedAt = item.DownloadedAt,
        };

        public DownloadHistoryItem ToItem(string file) => new(
            Title,
            file,
            DurationTicks is { } ticks ? TimeSpan.FromTicks(ticks) : null,
            Url,
            DownloadedAt);
    }
}
