using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Beutl.Extensibility;
using Beutl.Extensions.YtDlp.Services;
using Beutl.Extensions.YtDlp.Settings;
using Beutl.Extensions.YtDlp.ViewModels;
using Beutl.RuntimeComponents;

namespace Beutl.Extensions.YtDlp.Tests;

public class YtDlpComponentTests
{
    private string _root = "";
    private string? _previousHome;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "Beutl.Extensions.YtDlp.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _previousHome = Environment.GetEnvironmentVariable(BeutlEnvironment.HomeVariable);
        Environment.SetEnvironmentVariable(BeutlEnvironment.HomeVariable, _root);
    }

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable(BeutlEnvironment.HomeVariable, _previousHome);
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static string PlatformExecutableName(string stem) => OperatingSystem.IsWindows() ? stem + ".exe" : stem;

    [Test]
    public void PreparePayload_RenamesRootExecutableAndKeepsInternalFolder()
    {
        File.WriteAllText(Path.Combine(_root, PlatformExecutableName("yt-dlp_macos")), "bin");
        Directory.CreateDirectory(Path.Combine(_root, "_internal"));
        File.WriteAllText(Path.Combine(_root, "_internal", "Python"), "lib");

        YtDlpComponent.PreparePayload(_root);

        string executable = Path.Combine(_root, YtDlpLocator.ExecutableFileName);
        Assert.That(File.Exists(executable), Is.True);
        Assert.That(File.Exists(Path.Combine(_root, "_internal", "Python")), Is.True);
        Assert.That(YtDlpLocator.IsUnpackagedBuild(executable), Is.True);
        if (!OperatingSystem.IsWindows())
        {
            Assert.That(File.GetUnixFileMode(executable).HasFlag(UnixFileMode.UserExecute), Is.True);
        }
    }

    [Test]
    public void PreparePayload_HoistsSingleNestedFolder()
    {
        string nested = Path.Combine(_root, "yt-dlp_linux");
        Directory.CreateDirectory(Path.Combine(nested, "_internal"));
        File.WriteAllText(Path.Combine(nested, PlatformExecutableName("yt-dlp_linux")), "bin");
        File.WriteAllText(Path.Combine(nested, "_internal", "lib.so"), "lib");

        YtDlpComponent.PreparePayload(_root);

        Assert.That(File.Exists(Path.Combine(_root, YtDlpLocator.ExecutableFileName)), Is.True);
        Assert.That(File.Exists(Path.Combine(_root, "_internal", "lib.so")), Is.True);
        Assert.That(Directory.Exists(nested), Is.False);
    }

    [Test]
    public void PreparePayload_ThrowsWhenNoExecutableIsPresent()
    {
        File.WriteAllText(Path.Combine(_root, "README.txt"), "nothing here");

        Assert.Throws<InvalidOperationException>(() => YtDlpComponent.PreparePayload(_root));
    }

    [Test]
    public void IsUnpackagedBuild_IsFalseForLoneExecutable()
    {
        string executable = Path.Combine(_root, YtDlpLocator.ExecutableFileName);
        File.WriteAllText(executable, "bin");

        Assert.That(YtDlpLocator.IsUnpackagedBuild(executable), Is.False);
    }

    [Test]
    public async Task InstallsUpdatesAndUninstallsWhatTheReleaseHas()
    {
        using var server = new ReleaseServer("echo 2026.01.02");
        using var host = new Host(server);
        YtDlpEnvironment environment = host.Environment;

        RuntimeComponentResult result = await host.Installer.InstallAsync(reinstall: false, CancellationToken.None);

        Assert.That(result.IsInstalled, Is.True, result.Failure?.Message);
        Assert.That(environment.ExecutablePath.Value, Is.EqualTo(YtDlpLocator.ManagedExecutablePath));
        Assert.That(YtDlpLocator.IsUnpackagedBuild(YtDlpLocator.ManagedExecutablePath), Is.True);
        if (YtDlpReleaseAssets.GetDenoAssetName() != null)
            Assert.That(environment.JsRuntime, Is.EqualTo(new JsRuntime("deno", JsRuntime.ManagedDenoPath)));
        Assert.That(await host.FindInstalledAsync(),
            Is.EqualTo(new RuntimeComponentInfo("2026.01.02", YtDlpLocator.InstallDirectory)));

        server.Publish("echo 2026.02.03");
        var dialog = new YtDlpInstallDialogViewModel(host.Installer);
        await dialog.Install();
        Assert.Multiple(() =>
        {
            Assert.That(dialog.Error.Value, Is.Empty);
            Assert.That(dialog.IsCompleted.Value, Is.True);
            Assert.That(dialog.Progress.Value, Is.EqualTo(1));
            Assert.That(dialog.Status.Value, Does.Contain("2026.02.03"));
            Assert.That(environment.Version.Value, Is.EqualTo("2026.02.03"));
            Assert.That(File.Exists(JsRuntime.ManagedDenoPath), Is.EqualTo(YtDlpReleaseAssets.GetDenoAssetName() != null));
        });

        await host.Installer.UninstallAsync(CancellationToken.None);
        Assert.That(Directory.Exists(YtDlpLocator.InstallDirectory), Is.False);
        Assert.That(environment.ExecutablePath.Value, Is.Not.EqualTo(YtDlpLocator.ManagedExecutablePath));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task YtDlpIsInstalledEvenWhenDenoCannotBe(bool isDamaged)
    {
        using var server = new ReleaseServer("echo 2026.01.02");
        server.PublishDeno(isDamaged ? "echo deno 2.9.0" : "exit 1", isDamaged ? new string('0', 64) : null);
        using var host = new Host(server);

        RuntimeComponentResult result = await host.Installer.InstallAsync(reinstall: false, CancellationToken.None);

        Assert.That(result.IsInstalled, Is.True, result.Failure?.Message);
        Assert.That(host.Environment.Version.Value, Is.EqualTo("2026.01.02"));
        Assert.That(File.Exists(JsRuntime.ManagedDenoPath), Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AnUpdateThatFailsLeavesTheVersionBefore(bool isDamaged)
    {
        using var server = new ReleaseServer("echo 2026.01.02");
        using var host = new Host(server);
        await host.Installer.InstallAsync(reinstall: false, CancellationToken.None);

        // Either the file is not the one that the checksum is of, or its yt-dlp does not start.
        server.Publish(isDamaged ? "echo 2026.02.03" : "exit 1", isDamaged ? new string('0', 64) : null);
        var dialog = new YtDlpInstallDialogViewModel(host.Installer);
        await dialog.Install();

        Assert.That(dialog.Error.Value, Is.Not.Empty);
        Assert.That(host.Installer.Status.Failure?.Kind,
            Is.EqualTo(isDamaged ? RuntimeComponentFailureKind.Damaged : RuntimeComponentFailureKind.Other));
        Assert.That(await new YtDlpRunner(YtDlpLocator.ManagedExecutablePath).GetVersionAsync(), Is.EqualTo("2026.01.02"));
    }

    [Test]
    public async Task TheVersionIsKnownWhereTheSettingsNameAFileThatIsNotThere()
    {
        using var server = new ReleaseServer("echo 2026.01.02");
        using var host = new Host(server);
        host.Environment.Settings.ExecutablePath.Value = Path.Combine(_root, "gone");
        var dialog = new YtDlpInstallDialogViewModel(host.Installer);

        await dialog.Install();

        Assert.That(dialog.Status.Value, Does.Contain("2026.01.02"));
        Assert.That(await host.FindInstalledAsync(),
            Is.EqualTo(new RuntimeComponentInfo("2026.01.02", YtDlpLocator.InstallDirectory)));
        Assert.That(host.Environment.IsAvailable.Value, Is.False, "The tab still tells of the file that is not there.");
    }

    [Test]
    public async Task TheMcpToolInstallsWithTheSameInstaller()
    {
        using var server = new ReleaseServer("echo 2026.01.02");
        using var host = new Host(server);
        var tools = new YtDlpMcpToolExtension(host.Environment, host.Installer);
        using JsonDocument arguments = JsonDocument.Parse("{}");

        McpToolResult result = await tools.InvokeAsync(
            new McpToolCall(YtDlpMcpToolExtension.InstallTool, arguments.RootElement, null, new McpToolTests.TestServices()), CancellationToken.None);

        Assert.That(result.IsError, Is.False);
        Assert.That(result.StructuredContent!.Value.GetProperty("version").GetString(), Is.EqualTo("2026.01.02"));
    }

    [Test]
    public async Task OneThatTheSettingsNameIsNotReplaced()
    {
        string executable = Path.Combine(_root, "own", YtDlpLocator.ExecutableFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "");
        var settings = new YtDlpSettings();
        settings.ExecutablePath.Value = executable;

        Assert.That(await new YtDlpComponent(new YtDlpEnvironment(settings)).FindInstalledAsync(CancellationToken.None),
            Is.EqualTo(new RuntimeComponentInfo(null, Path.GetDirectoryName(executable), RuntimeComponentOrigin.External) { CanInstall = false }));
    }

    [Test]
    public void TheOtherExtensionsFindTheInstallerForAsLongAsThisOneIsLoaded()
    {
        using var manager = new RuntimeComponentManager();
        var context = new ExtensionContext(manager);
        var extension = new YtDlpComponentExtension();

        extension.Load(context);
        Assert.That(YtDlpComponentExtension.Installer, Is.SameAs(manager.Installers.Single()));
        Assert.That(YtDlpComponentExtension.Installer!.Owner, Is.SameAs(extension));

        extension.Unload(context);
        Assert.That(YtDlpComponentExtension.Installer, Is.Null);
        Assert.That(manager.Installers, Is.Empty);
    }

    private sealed class ExtensionContext(RuntimeComponentManager manager) : IExtensionContext, IServiceProvider
    {
        public IServiceProvider Services => this;

        public object? GetService(Type serviceType) => serviceType == typeof(RuntimeComponentManager) ? manager : null;
    }

    // A Beutl that installs from the server.
    private sealed class Host : IDisposable
    {
        private readonly RuntimeComponentManager _manager = new();
        private readonly YtDlpComponent _component;

        public Host(ReleaseServer server)
        {
            Environment = new YtDlpEnvironment(new YtDlpSettings());
            _component = new YtDlpComponent(Environment) { ReleaseBaseUri = server.Uri, DenoReleaseBaseUri = server.Uri };
            Installer = _manager.Register(_component);
        }

        public YtDlpEnvironment Environment { get; }

        public RuntimeComponentInstaller Installer { get; }

        public Task<RuntimeComponentInfo?> FindInstalledAsync() => _component.FindInstalledAsync(CancellationToken.None);

        public void Dispose() => _manager.Dispose();
    }

    // The latest release of yt-dlp, whose executable is a shell script.
    private sealed class ReleaseServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private byte[] _archive = [];
        private string _checksum = "";
        private byte[] _deno = [];
        private string _denoChecksum = "";

        public ReleaseServer(string script)
        {
            if (OperatingSystem.IsWindows())
                Assert.Ignore("The fixture uses a POSIX executable.");
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Uri = new Uri($"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/");
            }

            Publish(script);
            PublishDeno("echo 'deno 2.9.0 (stable)'");
            _listener.Prefixes.Add(Uri.AbsoluteUri);
            _listener.Start();
            _ = ServeAsync();
        }

        public Uri Uri { get; }

        public void Publish(string script, string? checksum = null)
        {
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                Write(archive, "yt-dlp_test", "#!/bin/sh\n" + script + "\n");
                Write(archive, "_internal/lib", "lib");
            }

            _archive = stream.ToArray();
            _checksum = checksum ?? Convert.ToHexStringLower(SHA256.HashData(_archive));

            static void Write(ZipArchive archive, string name, string content)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        public void PublishDeno(string script, string? checksum = null)
        {
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            using (var writer = new StreamWriter(archive.CreateEntry("deno").Open()))
            {
                writer.Write("#!/bin/sh\n" + script + "\n");
            }

            _deno = stream.ToArray();
            _denoChecksum = checksum ?? Convert.ToHexStringLower(SHA256.HashData(_deno));
        }

        public void Dispose() => _listener.Close();

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    HttpListenerContext context = await _listener.GetContextAsync();
                    string path = context.Request.Url!.AbsolutePath;
                    byte[] body = path == "/" + YtDlpReleaseAssets.ChecksumsAssetName
                        ? System.Text.Encoding.UTF8.GetBytes($"{_checksum}  {YtDlpReleaseAssets.GetAssetName()}\n")
                        : path.EndsWith(".sha256sum") ? System.Text.Encoding.UTF8.GetBytes($"{_denoChecksum}  deno.zip\n")
                        : path.StartsWith("/deno-") ? _deno
                        : _archive;
                    context.Response.ContentLength64 = body.Length;
                    await context.Response.OutputStream.WriteAsync(body);
                    context.Response.Close();
                }
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
            }
        }
    }
}
