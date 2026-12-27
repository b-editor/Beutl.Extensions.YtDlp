using Beutl.Extensibility;
using Beutl.Extensions.YtDlp.Resources;
using Beutl.Extensions.YtDlp.Services;
using Beutl.RuntimeComponents;
using Microsoft.Extensions.DependencyInjection;

namespace Beutl.Extensions.YtDlp;

// Lists yt-dlp in Beutl's settings, where it is installed, updated and uninstalled as well. Beutl loads this one before the other
// extensions of the package, and also in the installed MCP server.
[Export]
public sealed class YtDlpComponentExtension : RuntimeComponentExtension
{
    // The one installer of yt-dlp, which the dialog and the MCP tool ask, too.
    internal static RuntimeComponentInstaller? Installer { get; private set; }

    public override string Name => "yt-dlp Component";

    public override string DisplayName => Strings.DownloaderName;

    public override RuntimeComponent GetComponent() => new YtDlpComponent();

    public override void Load(IExtensionContext context)
    {
        base.Load(context);
        Installer = context.Services.GetRequiredService<RuntimeComponentManager>().Find(YtDlpComponent.ComponentId);
    }

    public override void Unload(IExtensionContext context)
    {
        Installer = null;
        base.Unload(context);
    }
}
