using System.Text.Json.Nodes;
using Beutl.Extensions.YtDlp.Services;
using Beutl.Extensions.YtDlp.ViewModels;

namespace Beutl.Extensions.YtDlp.Tests;

public class DownloadHistoryStoreTests
{
    private string _root = "";

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "Beutl.Extensions.YtDlp.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string CreateFile(string name)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, "x");
        return path;
    }

    [Test]
    public void Preview8History_KeepsDurationTicksAndDownloadedFiles()
    {
        string historyPath = Path.Combine(_root, "history.json");
        string file = CreateFile("動画.mp4");
        var saved = new JsonArray(new JsonObject
        {
            ["Title"] = "動画",
            ["FilePath"] = file,
            ["DurationTicks"] = 123456789L,
            ["Url"] = "https://example.com/video",
            ["DownloadedAt"] = "2026-09-08T00:00:00+00:00",
        });
        File.WriteAllText(historyPath, saved.ToJsonString());
        var store = new DownloadHistoryStore(historyPath);

        store.Refresh();
        Assert.That(store.Items.Single().Duration, Is.EqualTo(TimeSpan.FromTicks(123456789)));
        store.Add(new DownloadHistoryItem("New", file, null));

        JsonArray updated = JsonNode.Parse(File.ReadAllText(historyPath))!.AsArray();
        Assert.Multiple(() =>
        {
            Assert.That(updated[1]!["DurationTicks"]!.GetValue<long>(), Is.EqualTo(123456789L));
            Assert.That(File.Exists(file), Is.True);
        });
    }

    [Test]
    public void Add_PersistsAndReloadsNewestFirst()
    {
        string historyPath = Path.Combine(_root, ".beutl", "yt-dlp-history.json");
        string first = CreateFile("first.mp4");
        string second = CreateFile("second.mp4");
        var store = new DownloadHistoryStore(historyPath);

        store.Add(new DownloadHistoryItem("First", first, TimeSpan.FromSeconds(10), "https://a", new DateTimeOffset(2026, 9, 8, 0, 0, 0, TimeSpan.Zero)));
        store.Add(new DownloadHistoryItem("Second", second, null, "https://b", new DateTimeOffset(2026, 9, 8, 1, 0, 0, TimeSpan.Zero)));

        Assert.That(File.Exists(historyPath), Is.True, "the .beutl folder is created on demand");

        var reloaded = new DownloadHistoryStore(historyPath);
        reloaded.Refresh();

        Assert.That(reloaded.Items.Select(i => i.Title), Is.EqualTo(new[] { "Second", "First" }));
        Assert.That(reloaded.Items[1].Duration, Is.EqualTo(TimeSpan.FromSeconds(10)));
        Assert.That(reloaded.Items[1].Url, Is.EqualTo("https://a"));
    }

    [Test]
    public void Refresh_DropsEntriesWhoseFileIsGone()
    {
        string historyPath = Path.Combine(_root, "history.json");
        string kept = CreateFile("kept.mp4");
        string gone = CreateFile("gone.mp4");
        var store = new DownloadHistoryStore(historyPath);
        store.Add(new DownloadHistoryItem("Kept", kept, null));
        store.Add(new DownloadHistoryItem("Gone", gone, null));
        File.Delete(gone);

        var reloaded = new DownloadHistoryStore(historyPath);
        reloaded.Refresh();

        Assert.That(reloaded.Items.Select(i => i.Title), Is.EqualTo(new[] { "Kept" }));
    }

    [Test]
    public void Remove_UpdatesTheFileAndReportsWhetherItWasFound()
    {
        string historyPath = Path.Combine(_root, "history.json");
        string file = CreateFile("a.mp4");
        var store = new DownloadHistoryStore(historyPath);
        var item = new DownloadHistoryItem("A", file, null);
        store.Add(item);

        Assert.That(store.Remove(item), Is.True);
        Assert.That(store.Remove(item), Is.False);

        var reloaded = new DownloadHistoryStore(historyPath);
        reloaded.Refresh();
        Assert.That(reloaded.Items, Is.Empty);
        Assert.That(File.Exists(file), Is.True, "removing a history entry must not delete the download");
    }

    [Test]
    public void Add_CapsTheNumberOfEntries()
    {
        string historyPath = Path.Combine(_root, "history.json");
        string file = CreateFile("a.mp4");
        var store = new DownloadHistoryStore(historyPath);

        for (int i = 0; i < DownloadHistoryStore.MaxEntries + 5; i++)
        {
            store.Add(new DownloadHistoryItem($"Item {i}", file, null));
        }

        Assert.That(store.Items, Has.Count.EqualTo(DownloadHistoryStore.MaxEntries));
        Assert.That(store.Items[0].Title, Is.EqualTo($"Item {DownloadHistoryStore.MaxEntries + 4}"));
    }

    [Test]
    public void Refresh_ToleratesCorruptFile()
    {
        string historyPath = Path.Combine(_root, "history.json");
        File.WriteAllText(historyPath, "{ not json");
        var store = new DownloadHistoryStore(historyPath);

        Assert.DoesNotThrow(store.Refresh);
        Assert.That(store.Items, Is.Empty);
    }

    // Two stores for one file stand for the editor and the installed MCP server: they share no lock but the file's.
    [Test]
    public void ChangesOfAnotherProcessSurviveASave()
    {
        string historyPath = Path.Combine(_root, "history.json");
        var editor = new DownloadHistoryStore(historyPath);
        var server = new DownloadHistoryStore(historyPath);
        var old = new DownloadHistoryItem("Old", CreateFile("old.mp4"), null);
        editor.Add(old);
        server.Refresh();

        editor.Add(new DownloadHistoryItem("Editor", CreateFile("editor.mp4"), null));
        server.Add(new DownloadHistoryItem("Server", CreateFile("server.mp4"), null));
        Assert.That(server.Items.Select(i => i.Title), Is.EqualTo(new[] { "Server", "Editor", "Old" }));

        Assert.That(editor.Remove(old), Is.True);
        Assert.That(editor.Items.Select(i => i.Title), Is.EqualTo(new[] { "Server", "Editor" }));

        server.Add(new DownloadHistoryItem("Last", CreateFile("last.mp4"), null));
        editor.Refresh();
        Assert.That(editor.Items.Select(i => i.Title), Is.EqualTo(new[] { "Last", "Server", "Editor" }), "a removed entry must not return");
    }

    [Test]
    public async Task SavesAtTheSameTimeKeepEveryEntry()
    {
        string historyPath = Path.Combine(_root, "history.json");
        string file = CreateFile("a.mp4");

        await Task.WhenAll(Enumerable.Range(0, 4).Select(process => Task.Run(() =>
        {
            var store = new DownloadHistoryStore(historyPath);
            for (int i = 0; i < 25; i++) store.Add(new DownloadHistoryItem($"{process}-{i}", file, null));
        })));

        var reloaded = new DownloadHistoryStore(historyPath);
        reloaded.Refresh();
        Assert.That(reloaded.Items.Select(i => i.Title).Distinct().Count(), Is.EqualTo(100));
    }

    [Test]
    public void Refresh_KeepsTheRowsThatDidNotChange()
    {
        string historyPath = Path.Combine(_root, "history.json");
        var store = new DownloadHistoryStore(historyPath);
        store.Add(new DownloadHistoryItem("A", CreateFile("a.mp4"), null));
        int changes = 0;
        store.Items.CollectionChanged += (_, _) => changes++;

        store.Refresh();
        Assert.That(changes, Is.Zero);

        new DownloadHistoryStore(historyPath).Add(new DownloadHistoryItem("B", CreateFile("b.mp4"), null));
        store.Refresh();
        Assert.That(changes, Is.EqualTo(1));
        Assert.That(store.Items.Select(i => i.Title), Is.EqualTo(new[] { "B", "A" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void HistorySurvivesARenameOfTheProjectFolder(bool savedBy118)
    {
        string project = Path.Combine(_root, "Before");
        string renamed = Path.Combine(_root, "After");
        string media = Path.Combine(project, "resources", "yt-dlp", "動画.mp4");
        string outside = CreateFile("outside.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(media)!);
        File.WriteAllText(media, "x");
        string HistoryPath(string root) => Path.Combine(root, "Scene", ".beutl", DownloadHistoryStore.FileName);

        var store = DownloadHistoryStore.ForPath(HistoryPath(project));
        if (savedBy118)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
            File.WriteAllText(store.Path, new JsonArray(
                new JsonObject { ["Title"] = "Outside", ["FilePath"] = outside, ["DownloadedAt"] = "2026-12-02T00:00:00+00:00" },
                new JsonObject { ["Title"] = "Inside", ["FilePath"] = media, ["DownloadedAt"] = "2026-12-01T00:00:00+00:00" }).ToJsonString());
            store.Refresh();
        }
        else
        {
            store.Add(new DownloadHistoryItem("Inside", media, null));
            store.Add(new DownloadHistoryItem("Outside", outside, null));
        }

        Directory.Move(project, renamed);
        var moved = DownloadHistoryStore.ForPath(HistoryPath(renamed));
        moved.Refresh();

        string movedMedia = Path.Combine(renamed, "resources", "yt-dlp", "動画.mp4");
        Assert.That(moved.Items.Select(i => i.FilePath), Is.EqualTo(new[] { outside, movedMedia }));

        // Renamed back: the store of the first name still holds what it read before.
        moved.Add(new DownloadHistoryItem("New", movedMedia, null));
        Directory.Move(renamed, project);
        store.Refresh();
        Assert.That(store.Items.Select(i => i.FilePath), Is.EqualTo(new[] { media, outside, media }));

        // Moved to another depth, where the relative path to the file outside no longer leads to it.
        string deeper = Path.Combine(_root, "sub", "folder", "Project");
        Directory.CreateDirectory(Path.GetDirectoryName(deeper)!);
        Directory.Move(project, deeper);
        var far = DownloadHistoryStore.ForPath(HistoryPath(deeper));
        far.Refresh();
        Assert.That(far.Items.Select(i => i.Title), Is.EqualTo(new[] { "New", "Outside", "Inside" }));
    }

    [Test]
    public void AFileThatArrivesInACopiedProjectReplacesTheOriginalOne()
    {
        string original = Path.Combine(_root, "Original");
        string copy = Path.Combine(_root, "Copy");
        Directory.CreateDirectory(original);
        Directory.CreateDirectory(copy);
        string media = Path.Combine(original, "a.mp4");
        File.WriteAllText(media, "x");
        // As yt-dlp may report it: the same file, but not the way it is read back.
        new DownloadHistoryStore(Path.Combine(original, "history.json"))
            .Add(new DownloadHistoryItem("A", Path.Combine(original, ".", "a.mp4"), null));
        File.Copy(Path.Combine(original, "history.json"), Path.Combine(copy, "history.json"));
        var store = new DownloadHistoryStore(Path.Combine(copy, "history.json"));
        store.Refresh();
        DownloadHistoryItem shown = store.Items.Single();
        Assert.That(Path.GetFullPath(shown.FilePath), Is.EqualTo(media));

        // A save in the meantime must not make the original the file of the copied project.
        var other = new DownloadHistoryItem("Other", CreateFile("other.mp4"), null);
        store.Add(other);
        Assert.That(store.Remove(other), Is.True);
        string copiedMedia = Path.Combine(copy, "a.mp4");
        File.Copy(media, copiedMedia);

        store.Refresh();
        Assert.That(store.Items.Single().FilePath, Is.EqualTo(copiedMedia));
        Assert.That(store.Remove(store.Items.Single()), Is.True);
        Assert.That(store.Items, Is.Empty);
    }

    [Test]
    public void Remove_FindsAnEntryWhoseFileIsReadBackUnderAnotherPath()
    {
        string file = CreateFile("a.mp4");
        var store = new DownloadHistoryStore(Path.Combine(_root, "history.json"));
        var item = new DownloadHistoryItem("A", Path.Combine(_root, ".", "a.mp4"), null);
        store.Add(item);

        Assert.That(store.Remove(item), Is.True);
        store.Refresh();
        Assert.That(store.Items, Is.Empty);
        Assert.That(File.Exists(file), Is.True);
    }

    [Test]
    public void AFileThatIsAwayDuringASaveKeepsItsEntry()
    {
        string media = CreateFile("a.mp4");
        string away = Path.Combine(_root, "away.mp4");
        var store = new DownloadHistoryStore(Path.Combine(_root, "history.json"));
        store.Add(new DownloadHistoryItem("A", media, null));

        // As when the drive that holds the file is disconnected.
        File.Move(media, away);
        store.Add(new DownloadHistoryItem("B", CreateFile("b.mp4"), null));
        Assert.That(store.Items.Select(i => i.Title), Is.EqualTo(new[] { "B" }));

        File.Move(away, media);
        store.Refresh();
        Assert.That(store.Items.Select(i => i.Title), Is.EqualTo(new[] { "B", "A" }));
    }

    [Test]
    public void Refresh_ConvertsOldEntriesOnlyWithTheLock()
    {
        string historyPath = Path.Combine(_root, "history.json");
        string saved = new JsonArray(new JsonObject
        {
            ["Title"] = "Old",
            ["FilePath"] = CreateFile("a.mp4"),
            ["DownloadedAt"] = "2026-12-01T00:00:00+00:00",
        }).ToJsonString();
        File.WriteAllText(historyPath, saved);
        var store = new DownloadHistoryStore(historyPath);

        using (new FileStream(historyPath + ".lock", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            store.Refresh();
        }

        Assert.That(store.Items.Single().Title, Is.EqualTo("Old"));
        Assert.That(File.ReadAllText(historyPath), Is.EqualTo(saved));

        store.Refresh();
        Assert.That((string?)JsonNode.Parse(File.ReadAllText(historyPath))![0]!["RelativePath"], Is.EqualTo("a.mp4"));
    }

    [Test]
    public void Remove_WorksInAProjectThatComesFromWindows()
    {
        string historyPath = Path.Combine(_root, "history.json");
        CreateFile("a.mp4");
        File.WriteAllText(historyPath, new JsonArray(new JsonObject
        {
            ["Title"] = "A",
            ["FilePath"] = @"Z:\Project\a.mp4",
            ["RelativePath"] = "a.mp4",
            ["DownloadedAt"] = "2026-12-01T00:00:00+00:00",
        }).ToJsonString());
        var store = new DownloadHistoryStore(historyPath);
        store.Refresh();

        Assert.That(store.Remove(store.Items.Single()), Is.True);
        Assert.That(store.Items, Is.Empty);
        Assert.That(JsonNode.Parse(File.ReadAllText(historyPath))!.AsArray(), Is.Empty);
    }

    [Test]
    public void ForPath_ReturnsOneInstancePerFile()
    {
        string historyPath = Path.Combine(_root, "history.json");

        DownloadHistoryStore a = DownloadHistoryStore.ForPath(historyPath);
        DownloadHistoryStore b = DownloadHistoryStore.ForPath(Path.Combine(_root, ".", "history.json"));
        DownloadHistoryStore other = DownloadHistoryStore.ForPath(Path.Combine(_root, "other.json"));

        Assert.That(b, Is.SameAs(a));
        Assert.That(other, Is.Not.SameAs(a));
    }
}
