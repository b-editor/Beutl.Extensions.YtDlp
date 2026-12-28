using Avalonia.Threading;

namespace Beutl.Extensions.YtDlp.Tests;

// The first thread that asks for Dispatcher.UIThread owns it. Without this, that can be a thread pool thread that reads
// yt-dlp's output, and a test could then not run the dispatcher.
[SetUpFixture]
public class UIThreadSetup
{
    [OneTimeSetUp]
    public void ClaimTheDispatcher() => Dispatcher.UIThread.VerifyAccess();
}
