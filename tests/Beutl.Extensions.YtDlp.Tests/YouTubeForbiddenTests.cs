using System.Runtime.InteropServices;
using Beutl.Extensions.YtDlp.Models;
using Beutl.Extensions.YtDlp.Services;

namespace Beutl.Extensions.YtDlp.Tests;

public class YouTubeForbiddenTests
{
    private const string Forbidden = "echo 'ERROR: unable to download video data: HTTP Error 403: Forbidden' >&2; exit 1";
    private const string YouTube = "https://www.youtube.com/watch?v=abc";
    private string _root = "";

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "Beutl.Extensions.YtDlp.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    // Each call of the fake yt-dlp runs the next of the scripts.
    private YtDlpRunner Fake(JsRuntime? runtime, params string[] calls)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("The fixture uses a POSIX executable.");
            return null!;
        }

        string cases = string.Join("\n", calls.Select((c, i) => $"{i + 1}) {c} ;;"));
        string path = Path.Combine(_root, "fake");
        File.WriteAllText(path, $"""
            #!/bin/sh
            echo "$*" >> '{_root}/calls'
            case $(wc -l < '{_root}/calls' | tr -d ' ') in
            {cases}
            esac
            touch '{_root}/out.mp4'
            echo '{YtDlpArguments.OutputFilePrefix}{_root}/out.mp4'

            """);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new YtDlpRunner(path, runtime);
    }

    private string[] Calls => File.ReadAllLines(Path.Combine(_root, "calls"));

    private Task<IReadOnlyList<string>> Download(YtDlpRunner runner, string url = YouTube, string? extra = null)
        => runner.DownloadAsync(new YtDlpDownloadRequest(url, _root, FormatPreset.Best, null, "/ffmpeg", extra), null, null);

    [Test]
    public async Task RetriesWithoutVisionOs()
    {
        YtDlpRunner runner = Fake(new JsRuntime("deno", "/deno"), Forbidden);

        Assert.That(await Download(runner), Has.Count.EqualTo(1));
        Assert.That(Calls, Has.Length.EqualTo(2));
        Assert.That(Calls[0], Does.StartWith("--js-runtimes deno:/deno ").And.Not.Contain("player_client"));
        Assert.That(Calls[1], Does.Contain("youtube:player_client=default,-visionos "));
    }

    [Test]
    public async Task RetriesWithAClientThatNeedsNoRuntime()
    {
        YtDlpRunner runner = Fake(null, "echo 'WARNING: [youtube] No supported JavaScript runtime could be found.' >&2; " + Forbidden);

        await Download(runner);
        Assert.That(Calls[1], Does.Contain("youtube:player_client=default,ios_producer,-visionos "));
    }

    [TestCase(false, "--no-warnings", "default,ios_producer,-visionos")]
    [TestCase(true, "--no-warnings --no-js-runtimes", "default,ios_producer,-visionos")]
    [TestCase(false, "--js-runtimes=quickjs", "default,-visionos")]
    public async Task ChoosesTheFallbackFromTheEnabledRuntimes(bool hasRuntime, string extra, string clients)
    {
        YtDlpRunner runner = Fake(hasRuntime ? new JsRuntime("deno", "/deno") : null, Forbidden);

        await Download(runner, extra: extra);
        Assert.That(Calls[1], Does.Contain($"youtube:player_client={clients} "));
    }

    [Test]
    public async Task FallsBackToTheDefaultClients()
    {
        YtDlpRunner runner = Fake(null, Forbidden, "echo 'ERROR: Requested format is not available' >&2; exit 1");

        Assert.That(await Download(runner), Has.Count.EqualTo(1));
        Assert.That(Calls, Has.Length.EqualTo(3));
        Assert.That(Calls[2], Does.Not.Contain("player_client"));
    }

    [Test]
    public async Task ReportsAFileOfSeveralAttemptsOnce()
    {
        YtDlpRunner runner = Fake(null, Forbidden, $"echo '{YtDlpArguments.OutputFilePrefix}{_root}/out.mp4'; {Forbidden}");

        Assert.That(await Download(runner), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task GivesUpWithTheForbiddenError()
    {
        YtDlpRunner runner = Fake(null, Forbidden, "echo 'ERROR: other' >&2; exit 1", Forbidden);

        var error = await Assert.ThrowsAsync<YtDlpException>(async () => await Download(runner));
        Assert.That(error!.Message, Does.Contain("403"));
        Assert.That(Calls, Has.Length.EqualTo(3));
    }

    [Test]
    public async Task DoesNotRetryOtherSites()
    {
        YtDlpRunner runner = Fake(null, Forbidden);

        await Assert.ThrowsAsync<YtDlpException>(async () => await Download(runner, "https://example.com/v"));
        Assert.That(Calls, Has.Length.EqualTo(1));
    }

    [Test]
    public void TheUsersOwnOptionsWin()
    {
        string[] args = ["--no-js-runtimes", "--extractor-args=youtube:player_client=web", "--", YouTube];

        Assert.That(YtDlpArguments.WithDefaults(args, new JsRuntime("node", "/node"), "default"), Is.EqualTo(args));
    }

    [TestCase("https://youtu.be/abc", true)]
    [TestCase("music.youtube.com/watch?v=abc", true)]
    [TestCase("https://notyoutube.com/", false)]
    public void RecognizesYouTube(string url, bool expected)
        => Assert.That(YtDlpArguments.IsYouTubeUrl(url), Is.EqualTo(expected));

    [TestCase("deno", "deno 2.9.10 (stable, release, aarch64-apple-darwin)\nv8 15", true)]
    [TestCase("deno", "deno 2.2.0", false)]
    [TestCase("node", "v22.0.0\n", true)]
    [TestCase("node", "v20.11.0", false)]
    [TestCase("node", "deno 22.0.0", false)]
    public void ChecksTheRuntimeVersion(string name, string output, bool expected)
        => Assert.That(JsRuntime.IsSupportedVersion(name, output), Is.EqualTo(expected));

    [Test]
    public void DescribesDenoReleases()
    {
        string hash = new('a', 64);
        Assert.That(YtDlpReleaseAssets.GetDenoAssetName(HostPlatform.Windows, Architecture.X64),
            Is.EqualTo("deno-x86_64-pc-windows-msvc.zip"));
        Assert.That(YtDlpReleaseAssets.GetDenoAssetName(HostPlatform.Windows, Architecture.X86), Is.Null);
        Assert.That(YtDlpReleaseAssets.FindDenoChecksum($"{hash}  deno.zip\n"), Is.EqualTo(hash));
        Assert.That(YtDlpReleaseAssets.FindDenoChecksum($"\r\nAlgorithm : SHA256\r\nHash      : {hash.ToUpperInvariant()}\r\n"),
            Is.EqualTo(hash));
        Assert.That(YtDlpReleaseAssets.FindDenoChecksum("Not Found"), Is.Null);
    }
}
