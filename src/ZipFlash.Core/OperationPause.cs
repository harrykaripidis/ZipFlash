using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ZipFlash.Core;

/// <summary>
/// Pause/resume controller for archive operations. The 7-Zip engine has no native pause, so an
/// operation is paused by suspending every registered child process (NtSuspendProcess) and resumed
/// by releasing them again (NtResumeProcess). The controller is thread-safe, never lets a P/Invoke
/// failure escape and tracks which processes it actually suspended so a process is never
/// double-suspended (Windows keeps a per-process suspend count).
/// </summary>
public sealed class OperationController
{
    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    private sealed class Entry
    {
        public Entry(Process process) => Process = process;
        public Process Process { get; }
        public bool Suspended { get; set; }
    }

    private readonly object _gate = new();
    private readonly List<Entry> _entries = [];
    private bool _paused;
    private long _pauseStartedAt;
    private long _pausedTicks;
    private TaskCompletionSource? _resumeSignal;

    /// <summary>True while the controller is in the paused state.</summary>
    public bool IsPaused
    {
        get { lock (_gate) return _paused; }
    }

    /// <summary>Number of child processes currently registered (still tracked until unregistered).</summary>
    internal int TrackedProcessCount
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>
    /// Cumulative time spent paused, including the current pause up to now. Stops growing while running.
    /// </summary>
    public TimeSpan PausedDuration
    {
        get
        {
            lock (_gate)
            {
                var ticks = _pausedTicks;
                if (_paused)
                {
                    var now = Stopwatch.GetTimestamp();
                    if (now > _pauseStartedAt) ticks += now - _pauseStartedAt;
                }
                if (ticks <= 0) return TimeSpan.Zero;
                var spanTicks = (long)Math.Round(ticks * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));
                return new TimeSpan(Math.Max(0, spanTicks));
            }
        }
    }

    /// <summary>Suspends every registered live process. No-op when already paused.</summary>
    public void Pause()
    {
        lock (_gate)
        {
            if (_paused) return;
            _paused = true;
            _pauseStartedAt = Stopwatch.GetTimestamp();
            _resumeSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            foreach (var entry in _entries)
            {
                if (entry.Suspended) continue;
                if (TrySuspend(entry.Process)) entry.Suspended = true;
            }
        }
    }

    /// <summary>Resumes every process this controller suspended and accumulates the paused time. No-op when not paused.</summary>
    public void Resume()
    {
        lock (_gate)
        {
            if (!_paused) return;
            ResumeCore();
        }
    }

    /// <summary>Resumes anything still suspended, forgets all processes and clears the paused state and timers.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            ResumeCore();
            _entries.Clear();
            _paused = false;
            _pausedTicks = 0;
            _pauseStartedAt = 0;
        }
    }

    /// <summary>
    /// Registers a child process with this controller. If the controller is paused the process is
    /// suspended immediately. Unregistering is the caller's responsibility when the process ends.
    /// </summary>
    public void RegisterProcess(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        lock (_gate)
        {
            var entry = FindEntry(process);
            if (entry is null)
            {
                entry = new Entry(process);
                _entries.Add(entry);
            }
            if (_paused && !entry.Suspended && TrySuspend(process))
                entry.Suspended = true;
        }
    }

    /// <summary>
    /// Removes a process from the controller without resuming it. The process is exiting (or was
    /// killed), so resuming it is unnecessary and could let a dying child run again.
    /// </summary>
    public void UnregisterProcess(Process? process)
    {
        if (process is null) return;
        lock (_gate)
        {
            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(_entries[i].Process, process))
                {
                    _entries.RemoveAt(i);
                    break;
                }
            }
        }
    }

    private Entry? FindEntry(Process process)
    {
        for (var i = 0; i < _entries.Count; i++)
            if (ReferenceEquals(_entries[i].Process, process)) return _entries[i];
        return null;
    }

    private void ResumeCore()
    {
        if (_paused)
        {
            var now = Stopwatch.GetTimestamp();
            if (now > _pauseStartedAt) _pausedTicks += now - _pauseStartedAt;
        }
        _paused = false;
        _pauseStartedAt = 0;
        var signal = _resumeSignal;
        _resumeSignal = null;
        foreach (var entry in _entries)
        {
            if (!entry.Suspended) continue;
            entry.Suspended = false;
            if (IsAlive(entry.Process)) TryResume(entry.Process);
        }
        signal?.TrySetResult();
    }

    /// <summary>
    /// Blocks the calling thread while the controller is paused. Used by in-process archive code
    /// (streaming tar.gz writer/reader, byte pumps) that can't be suspended at the OS level.
    /// Returns immediately when not paused; throws <see cref="OperationCanceledException"/> promptly
    /// if <paramref name="ct"/> is canceled while waiting.
    /// </summary>
    public void WaitWhilePaused(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        while (true)
        {
            Task? wait;
            lock (_gate)
            {
                if (!_paused) return;
                wait = _resumeSignal?.Task;
            }
            if (wait is null)
            {
                // A paused controller always has a signal; fall back to a short sleep if that ever changes.
                if (ct.WaitHandle.WaitOne(10)) ct.ThrowIfCancellationRequested();
                continue;
            }
            try
            {
                wait.Wait(ct);
            }
            catch (OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                throw;
            }
            catch (AggregateException)
            {
                // The resume signal never faults; loop and re-check the paused state.
            }
        }
    }

    /// <summary>
    /// Asynchronous counterpart of <see cref="WaitWhilePaused"/>: completes immediately when not paused,
    /// otherwise waits until <see cref="Resume"/> / <see cref="Reset"/> (or throws when <paramref name="ct"/> is canceled).
    /// </summary>
    public async Task WaitWhilePausedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        while (true)
        {
            Task? wait;
            lock (_gate)
            {
                if (!_paused) return;
                wait = _resumeSignal?.Task;
            }
            if (wait is null)
            {
                await Task.Delay(10, ct).ConfigureAwait(false);
                continue;
            }
            try
            {
                await wait.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                throw;
            }
        }
    }

    /// <summary>
    /// Returns <paramref name="totalElapsed"/> minus the pause time accumulated since <paramref name="pauseBaseline"/>
    /// (a <see cref="PausedDuration"/> snapshot taken when the operation started). Used for speed/ETA math.
    /// </summary>
    public TimeSpan ExcludePaused(TimeSpan totalElapsed, TimeSpan pauseBaseline)
    {
        var paused = PausedDuration - pauseBaseline;
        if (paused <= TimeSpan.Zero) return totalElapsed;
        var active = totalElapsed - paused;
        return active > TimeSpan.Zero ? active : TimeSpan.Zero;
    }

    private static bool IsAlive(Process process)
    {
        try { return !process.HasExited; }
        catch { return false; }
    }

    private static bool TrySuspend(Process process)
    {
        try
        {
            if (process.HasExited) return false;
            var handle = process.Handle;
            if (handle == IntPtr.Zero) return false;
            return NtSuspendProcess(handle) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryResume(Process process)
    {
        try
        {
            if (process.HasExited) return false;
            var handle = process.Handle;
            if (handle == IntPtr.Zero) return false;
            return NtResumeProcess(handle) == 0;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Ambient pause controller for the current async operation flow. The app wraps archive operations
/// in <see cref="Use"/>; the engine backend picks the controller up when it starts 7z processes.
/// </summary>
public static class OperationPause
{
    private static readonly AsyncLocal<OperationController?> Ambient = new();

    /// <summary>The controller active for the current async flow, or null when the operation isn't pausable.</summary>
    public static OperationController? Current => Ambient.Value;

    /// <summary>Makes <paramref name="controller"/> ambient for the current async flow until the returned scope is disposed.</summary>
    public static IDisposable Use(OperationController? controller) => new Scope(controller);

    private sealed class Scope : IDisposable
    {
        private readonly OperationController? _previous;
        private bool _disposed;

        public Scope(OperationController? controller)
        {
            _previous = Ambient.Value;
            Ambient.Value = controller;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Ambient.Value = _previous;
        }
    }
}
