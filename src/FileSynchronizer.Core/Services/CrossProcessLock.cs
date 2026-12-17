using System.IO;

namespace FileSynchronizer.Core.Services;

/// <summary>
/// Lock shared by all FileSynchronizer processes of the user (UI, interactive CLI, CLI from Task Scheduler):
/// an exclusively opened file "&lt;directory&gt;/&lt;name&gt;.lock". The operating system releases it when the process
/// ends, also after a crash, so a stale lock can never block the user. Not thread-affine (unlike a Mutex),
/// so it can be released after an await on another thread.
/// </summary>
public sealed class CrossProcessLock : IDisposable
{
    private FileStream? _stream;

    private CrossProcessLock(FileStream stream)
    {
        _stream = stream;
    }

    /// <summary>The lock, or null when another holder (in this or another process) has it.</summary>
    public static CrossProcessLock? TryAcquire(string directory, string name)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name + ".lock");
        try
        {
            var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 1, FileOptions.DeleteOnClose);
            return new CrossProcessLock(stream);
        }
        catch (IOException)
        {
            return null; // sharing violation - held by someone else
        }
        catch (UnauthorizedAccessException)
        {
            return null; // the previous holder's file is being deleted right now
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _stream, null)?.Dispose();
    }
}
