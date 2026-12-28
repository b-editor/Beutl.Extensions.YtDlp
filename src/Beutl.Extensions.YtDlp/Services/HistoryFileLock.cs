using System.Diagnostics;

namespace Beutl.Extensions.YtDlp.Services;

// Keeps the other processes that share a history file (the installed MCP server, another Beutl) from changing it between
// this one's read and write. As with Beutl's own settings files, the lock is "<file>.lock" held open with no sharing, so
// it is released even when its process crashes. It is never deleted: a process that waits for it and one that creates it
// anew would each hold a lock.
internal static class HistoryFileLock
{
    private const int RetryIntervalMilliseconds = 10;

    // The editor saves on the UI thread, so it does not wait for longer than this.
    private static readonly TimeSpan s_waitLimit = TimeSpan.FromSeconds(1);

    // Null when the lock cannot be taken. The caller then goes on without it, since losing a concurrent change is
    // better than not saving at all.
    public static FileStream? TryAcquire(string file)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (IsContention(ex) && Stopwatch.GetElapsedTime(started) < s_waitLimit)
            {
                Thread.Sleep(RetryIntervalMilliseconds);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    // .NET reports ERROR_SHARING_VIOLATION on Windows and EWOULDBLOCK on Unix.
    private static bool IsContention(IOException exception) => exception.HResult
        == (OperatingSystem.IsWindows() ? unchecked((int)0x80070020) : OperatingSystem.IsMacOS() ? 35 : 11);
}
