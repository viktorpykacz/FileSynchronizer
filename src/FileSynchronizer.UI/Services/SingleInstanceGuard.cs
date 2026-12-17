using System.Runtime.InteropServices;

namespace FileSynchronizer.UI.Services;

/// <summary>
/// Ensures only one UI instance runs per user session. Two instances would each run their own
/// USB auto-sync for the same jobs at the same time (the engine lock only works inside one process).
/// A second launch signals the running instance to show its window and then exits.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\FileSynchronizer.UI.SingleInstance";
    private const string ActivateEventName = @"Local\FileSynchronizer.UI.Activate";

    private const int AsfwAny = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activateEvent;
    private readonly RegisteredWaitHandle _activateRegistration;
    private bool _disposed;

    /// <summary>
    /// Raised on a thread-pool thread when another launch asks this instance to show itself.
    /// </summary>
    public event Action? ActivationRequested;

    private SingleInstanceGuard(Mutex mutex, EventWaitHandle activateEvent)
    {
        _mutex = mutex;
        _activateEvent = activateEvent;
        _activateRegistration = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => ActivationRequested?.Invoke(),
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: false);
    }

    /// <summary>
    /// Returns the guard when this process is the first instance, or null when another instance already runs.
    /// </summary>
    public static SingleInstanceGuard? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: false, MutexName);
        bool owned;
        try
        {
            owned = mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // Previous instance crashed without releasing - the mutex is now ours.
            owned = true;
        }

        if (!owned)
        {
            mutex.Dispose();
            return null;
        }

        var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        return new SingleInstanceGuard(mutex, activateEvent);
    }

    /// <summary>
    /// Asks the already running instance to bring its window to front.
    /// </summary>
    public static bool SignalRunningInstance()
    {
        try
        {
            using var activateEvent = EventWaitHandle.OpenExisting(ActivateEventName);
            // This process was started by the user, so it may hand the foreground right to the running
            // instance - otherwise Windows only flashes its taskbar button instead of showing the window.
            AllowSetForegroundWindow(AsfwAny);
            return activateEvent.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // The first instance is still starting (or just exiting) - nothing to activate.
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _activateRegistration.Unregister(null);
        _activateEvent.Dispose();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Released from a different thread than the owner - the OS releases it on process exit anyway.
        }
        _mutex.Dispose();
    }
}
