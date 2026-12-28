using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Beutl.Editor.Services;
using Beutl.Extensibility;
using Beutl.Extensions.YtDlp.Services;
using Beutl.Extensions.YtDlp.Settings;
using Beutl.ProjectSystem;
using Beutl.Services;
using Reactive.Bindings;

namespace Beutl.Extensions.YtDlp.Tests;

public class McpToolTests
{
    private string _root = null!;
    private Scene _scene = null!;
    private RecordingElementAdder _adder = null!;
    private TestEditorContext _editor = null!;
    private YtDlpEnvironment _environment = null!;
    private YtDlpMcpToolExtension _tools = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "Beutl.Extensions.YtDlp.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _scene = new Scene { Uri = new Uri(Path.Combine(_root, "scene.beutl")) };
        _adder = new RecordingElementAdder();
        _editor = new TestEditorContext(_scene, _adder);
        _environment = new YtDlpEnvironment(new YtDlpSettings());
        _tools = new YtDlpMcpToolExtension(_environment);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void ToolsArePrefixedAndDoNotDeclareTheRoutingArgument()
    {
        Assert.Multiple(() =>
        {
            Assert.That(_tools.Tools.Select(t => t.Name), Is.Unique);
            foreach (McpToolDefinition tool in _tools.Tools)
            {
                Assert.That(tool.Name, Does.StartWith("ytdlp_"));
                Assert.That(tool.InputSchema.GetProperty("additionalProperties").GetBoolean(), Is.False, tool.Name);
                Assert.That(tool.InputSchema.GetProperty("properties").TryGetProperty("instanceId", out _), Is.False, tool.Name);
            }
        });
    }

    [Test]
    public async Task DownloadSavesToTheProjectFolderRecordsHistoryAndPlacesAboveTheRequestedLayer()
    {
        UseYtDlpScript("""
            for arg do
                if [ "$previous" = '-P' ]; then directory="$arg"; fi
                if [ "$previous" = '-f' ]; then format="$arg"; fi
                previous="$arg"
            done
            if [ "$1" = '--dump-single-json' ]; then
                printf '%s\n' '{"title":"Test video","duration":12.5,"webpage_url":"https://example.org/canonical","formats":[{"format_id":"137","vcodec":"avc1","acodec":"none","ext":"mp4","height":1080}]}'
            else
                printf '%s\n' "$format" > "$(dirname "$0")/format"
                printf 'media' > "$directory/clip.mp4"
                printf '[beutl:file]%s/clip.mp4\n' "$directory"
            fi
            """);
        _scene.AddChild(
            new Element { Start = { Value = MediaTime.FromSeconds(1) }, Length = { Value = MediaTime.FromSeconds(4) }, ZIndex = { Value = 2 } },
            ElementOverlapHandling.Auto, true);

        McpToolResult result = await InvokeAsync(YtDlpMcpToolExtension.DownloadTool, """
            {"url":"example.org/watch?v=1","formatId":"137","startSeconds":2,"layer":1}
            """);

        Assert.That(result.IsError, Is.False, Text(result));
        string expectedFile = Path.Combine(_root, "resources", "yt-dlp", "clip.mp4");
        JsonElement json = result.StructuredContent!.Value;
        JsonElement timeline = json.GetProperty("files")[0].GetProperty("timeline");
        ElementDescription description = _adder.Descriptions.Single();
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(Path.Combine(_root, "format")).Trim(), Is.EqualTo("137+ba/137"));
            Assert.That(json.GetProperty("files")[0].GetProperty("filePath").GetString(), Is.EqualTo(expectedFile));
            Assert.That(json.GetProperty("url").GetString(), Is.EqualTo("https://example.org/canonical"));
            Assert.That(json.GetProperty("history").GetString(), Is.EqualTo("scene"));
            Assert.That(description.Start, Is.EqualTo(MediaTime.FromSeconds(2)));
            Assert.That(description.Length, Is.EqualTo(MediaTime.FromSeconds(12.5)));
            // Layer 2 is occupied, and a video needs two free layers for its audio companion.
            Assert.That(description.Layer, Is.EqualTo(3));
            Assert.That(timeline.GetProperty("layer").GetInt32(), Is.EqualTo(3));
            Assert.That(timeline.GetProperty("elements")[0].GetProperty("elementId").GetGuid(), Is.Not.EqualTo(Guid.Empty));
        });

        var history = DownloadHistoryStore.ForPath(SceneDownloadPaths.GetHistoryPath(_scene));
        Assert.That(history.Items.Single().FilePath, Is.EqualTo(expectedFile));
        Assert.That(history.Items.Single().Title, Is.EqualTo("Test video"));
    }

    [Test]
    public async Task DownloadRejectsAFormatTheVideoDoesNotOffer()
    {
        UseYtDlpScript("""
            if [ "$1" = '--dump-single-json' ]; then
                printf '%s\n' '{"title":"Test video","formats":[{"format_id":"140","vcodec":"none","acodec":"mp4a"}]}'
            else
                touch "$0.download"
            fi
            """);

        McpToolResult result = await InvokeAsync(YtDlpMcpToolExtension.DownloadTool, """
            {"url":"https://example.org/video","formatId":"999","addToTimeline":false}
            """);

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.Contain("ytdlp_get_info"));
        Assert.That(File.Exists(Path.Combine(_root, "yt-dlp.download")), Is.False);
    }

    [Test]
    public async Task OutputDirectoryInsideTheProjectIsAccepted()
    {
        UseDownloadScript();
        string directory = Path.Combine(_root, "footage", "new");

        McpToolResult result = await InvokeAsync(YtDlpMcpToolExtension.DownloadTool,
            JsonSerializer.Serialize(new { url = "https://example.org/video", outputDirectory = directory, addToTimeline = false }));

        Assert.That(result.IsError, Is.False, Text(result));
        Assert.That(File.Exists(Path.Combine(directory, "clip.mp4")), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OutputDirectoryCannotLeadOutOfTheAllowedFolders(bool throughLink)
    {
        UseDownloadScript();
        string outside = Path.Combine(Path.GetTempPath(), "Beutl.Extensions.YtDlp.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            string directory = outside;
            if (throughLink)
            {
                // A link inside the project folder that points outside of it.
                directory = Path.Combine(_root, "link", "sub");
                Directory.CreateSymbolicLink(Path.Combine(_root, "link"), outside);
            }

            McpToolResult result = await InvokeAsync(YtDlpMcpToolExtension.DownloadTool,
                JsonSerializer.Serialize(new { url = "https://example.org/video", outputDirectory = directory, addToTimeline = false }));

            Assert.That(result.IsError, Is.True);
            Assert.That(Text(result), Does.Contain("must be inside"));
            Assert.That(Directory.EnumerateFileSystemEntries(outside), Is.Empty);
            Assert.That(File.Exists(Path.Combine(_root, "yt-dlp.called")), Is.False);
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [TestCase("ytsearch5:music")]
    [TestCase("/etc/passwd")]
    [TestCase("file:///etc/passwd")]
    [TestCase("ftp://example.org/video")]
    public async Task OnlyWebPagesArePassedToYtDlp(string url)
    {
        UseYtDlpScript("touch \"$0.called\"");

        McpToolResult result = await InvokeAsync(YtDlpMcpToolExtension.GetInfoTool,
            JsonSerializer.Serialize(new { url }));

        Assert.That(result.IsError, Is.True);
        Assert.That(File.Exists(Path.Combine(_root, "yt-dlp.called")), Is.False);
    }

    [Test]
    public async Task DownloadToTheTimelineNeedsAnOpenScene()
    {
        UseYtDlpScript("touch \"$0.called\"");

        McpToolResult result = await InvokeAsync(YtDlpMcpToolExtension.DownloadTool,
            """{"url":"https://example.org/video"}""", editor: null);

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.Contain("No Beutl editor is attached"));
        Assert.That(File.Exists(Path.Combine(_root, "yt-dlp.called")), Is.False);
    }

    [Test]
    public async Task DownloadWithoutAnEditorAnswersWithAnErrorInsteadOfThrowing()
    {
        // As in the installed MCP server: no editor, and the call runs on a thread pool thread.
        McpToolResult result = await Task.Run(async () => await InvokeAsync(YtDlpMcpToolExtension.DownloadTool,
            """{"url":"https://example.org/video"}""", editor: null));

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.Contain("No Beutl editor is attached").And.Contain("addToTimeline"));
    }

    // The installed MCP server creates the tools with the public constructor and loads no YtDlpExtension, so the settings
    // come from the profile. They are read once per process: this is the only test that may use them.
    [Test]
    public async Task InstalledServerDownloadsWithTheSettingsOfTheProfile()
    {
        UseDownloadScript();
        string executable = _environment.ExecutablePath.Value!;
        File.WriteAllText(Path.Combine(_root, "extensionsSettings.json"), JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [typeof(YtDlpExtension).FullName!] = new { ExecutablePath = executable },
        }));
        string? previousHome = Environment.GetEnvironmentVariable(BeutlEnvironment.HomeVariable);
        Environment.SetEnvironmentVariable(BeutlEnvironment.HomeVariable, _root);
        try
        {
            Assert.That(YtDlpExtension.Current, Is.Null);
            _tools = new YtDlpMcpToolExtension();

            McpToolResult result = await Task.Run(async () => await InvokeAsync(YtDlpMcpToolExtension.DownloadTool,
                """{"url":"https://example.org/video","destination":"materials","addToTimeline":false}""", editor: null));

            Assert.That(result.IsError, Is.False, Text(result));
            string expectedFile = Path.Combine(_root, "materials", "yt-dlp", "clip.mp4");
            JsonElement json = result.StructuredContent!.Value;
            Assert.That(File.Exists(Path.Combine(_root, "yt-dlp.called")), Is.True, "the executable of the settings is used");
            Assert.That(json.GetProperty("history").GetString(), Is.EqualTo("materials"));
            Assert.That(json.GetProperty("files")[0].GetProperty("filePath").GetString(), Is.EqualTo(expectedFile));

            // As the editor reads it.
            var saved = new DownloadHistoryStore(Path.Combine(_root, DownloadHistoryStore.FileName));
            saved.Refresh();
            Assert.That(saved.Items.Single().FilePath, Is.EqualTo(expectedFile));
            Assert.That(saved.Items.Single().Title, Is.EqualTo("Test video"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(BeutlEnvironment.HomeVariable, previousHome);
        }
    }

    [Test]
    public async Task StatusAnswersWithoutAnEditor()
    {
        McpToolResult result = await InvokeAsync(YtDlpMcpToolExtension.StatusTool, "{}", editor: null);

        Assert.That(result.IsError, Is.False, Text(result));
        Assert.That(result.StructuredContent!.Value.GetProperty("sceneOpen").GetBoolean(), Is.False);
    }

    [Test]
    public void TextsThatNameToolsUseTheListedNames()
    {
        // Beutl lists a tool as "<package ID>.<declared name>", and agents call it by that.
        var bare = new System.Text.RegularExpressions.Regex(@"(?<!Beutl\.Extensions\.YtDlp\.)ytdlp_[a-z_]+");
        Assert.Multiple(() =>
        {
            Assert.That(YtDlpMcpToolExtension.Listed(YtDlpMcpToolExtension.StatusTool), Is.EqualTo("Beutl.Extensions.YtDlp.ytdlp_get_status"));
            foreach (McpToolDefinition tool in _tools.Tools)
            {
                Assert.That(bare.IsMatch(tool.Description ?? ""), Is.False, tool.Name);
                Assert.That(bare.IsMatch(tool.InputSchema.GetRawText()), Is.False, tool.Name);
            }

            Assert.That(_tools.Capabilities, Is.Not.Null.And.Length.LessThanOrEqualTo(300));
        });
    }

    [Test]
    public async Task PlaylistsAreRejected()
    {
        UseYtDlpScript("""
            printf '%s\n' '{"_type":"playlist","entries":[{}]}'
            """);

        McpToolResult result = await InvokeAsync(YtDlpMcpToolExtension.DownloadTool,
            """{"url":"https://example.org/playlist","addToTimeline":false}""");

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.Contain("playlist"));
        Assert.That(_adder.Descriptions, Is.Empty);
    }

    [Test]
    public async Task SearchReturnsVideoUrls()
    {
        UseYtDlpScript("""
            printf '%s\n' '{"entries":[{"id":"abc","title":"Song","url":"https://www.youtube.com/watch?v=abc","duration":61,"view_count":5}]}'
            """);

        McpToolResult result = await InvokeAsync(YtDlpMcpToolExtension.SearchTool, """{"query":"song","count":1}""");

        Assert.That(result.IsError, Is.False, Text(result));
        JsonElement hit = result.StructuredContent!.Value.GetProperty("results").EnumerateArray().Single();
        Assert.Multiple(() =>
        {
            Assert.That(hit.GetProperty("url").GetString(), Is.EqualTo("https://www.youtube.com/watch?v=abc"));
            Assert.That(hit.GetProperty("title").GetString(), Is.EqualTo("Song"));
            Assert.That(hit.GetProperty("durationSeconds").GetDouble(), Is.EqualTo(61));
        });
    }

    [Test]
    public async Task MissingYtDlpPointsToTheInstallTool()
    {
        _environment.HasChecked.Value = true;

        McpToolResult result = await InvokeAsync(YtDlpMcpToolExtension.GetInfoTool, """{"url":"https://example.org/video"}""");

        Assert.That(result.IsError, Is.True);
        Assert.That(Text(result), Does.Contain(YtDlpMcpToolExtension.Listed(YtDlpMcpToolExtension.InstallTool)));
    }

    private ValueTask<McpToolResult> InvokeAsync(string tool, string arguments)
        => InvokeAsync(tool, arguments, _editor);

    private ValueTask<McpToolResult> InvokeAsync(string tool, string arguments, IEditorContext? editor)
    {
        using JsonDocument document = JsonDocument.Parse(arguments);
        var call = new McpToolCall(tool, document.RootElement.Clone(), editor, new TestServices());
        return _tools.InvokeAsync(call, CancellationToken.None);
    }

    private static string Text(McpToolResult result)
        => string.Join("\n", result.Content.OfType<McpTextContent>().Select(c => c.Text));

    private void UseDownloadScript()
    {
        UseYtDlpScript("""
            touch "$0.called"
            for arg do
                if [ "$previous" = '-P' ]; then directory="$arg"; fi
                previous="$arg"
            done
            if [ "$1" = '--dump-single-json' ]; then
                printf '%s\n' '{"title":"Test video"}'
            else
                mkdir -p "$directory"
                printf 'media' > "$directory/clip.mp4"
                printf '[beutl:file]%s/clip.mp4\n' "$directory"
            fi
            """);
    }

    private void UseYtDlpScript(string commands)
    {
        string executable = Path.Combine(_root, "yt-dlp");
        File.WriteAllText(executable, "#!/bin/sh\n" + commands + "\n");
        if (OperatingSystem.IsWindows())
            Assert.Ignore("The fixture uses a POSIX executable.");
        else
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _environment.ExecutablePath.Value = executable;
        _environment.HasChecked.Value = true;
    }

    private sealed class RecordingElementAdder : IElementAdder
    {
        public List<ElementDescription> Descriptions { get; } = [];

        public ValueTask<ElementAddResult> AddAsync(IReadOnlyList<ElementDescription> descriptions, CancellationToken cancellationToken)
        {
            Descriptions.AddRange(descriptions);
            return new(ElementAddResult.Succeeded(descriptions
                .Select(d => new ElementAddItemResult(d, new Element { ZIndex = { Value = d.Layer } }, []))
                .ToArray()));
        }
    }

    internal sealed class TestServices : IEditorContextServices
    {
        public IExtensionProvider ExtensionProvider => throw new NotSupportedException();

        public bool TryGetService<T>([NotNullWhen(true)] out T? service) where T : class
        {
            service = null;
            return false;
        }
    }

    private sealed class TestEditorClock : IEditorClock
    {
        public IReadOnlyReactiveProperty<MediaTime> CurrentTime { get; } = new ReactiveProperty<MediaTime>(MediaTime.FromSeconds(3));

        public IReadOnlyReactiveProperty<MediaTime> MaximumTime { get; } = new ReactiveProperty<MediaTime>(MediaTime.FromSeconds(60));

        public void Seek(MediaTime time) => throw new NotSupportedException();
    }

    private sealed class TestEditorContext(Scene scene, IElementAdder adder) : IEditorContext
    {
        private readonly TestEditorClock _clock = new();
        private readonly NotificationService _notifications = new();

        public CoreObject Object => scene;

        public EditorExtension Extension => throw new NotSupportedException();

        public IReactiveProperty<bool> IsEnabled { get; } = new ReactiveProperty<bool>(true);

        public object? GetService(Type serviceType) => serviceType == typeof(Scene) ? scene
            : serviceType == typeof(IEditorClock) ? _clock
            : serviceType == typeof(IElementAdder) ? adder
            : serviceType == typeof(INotificationService) ? _notifications
            : null;

        public T? FindToolTab<T>(Func<T, bool> condition) where T : IToolContext => default;

        public T? FindToolTab<T>() where T : IToolContext => default;

        public bool OpenToolTab(IToolContext item) => false;

        public void CloseToolTab(IToolContext item) { }
    }
}
