using Panopticon.Tools.WorldBuilder.Core;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// UI-free lifecycle for one staged WorldBuilder geospatial import. Start runs
/// <see cref="WorldBuilderGeospatialImporter.Run"/> in the background with progress and
/// cancellation and stages the produced document as a candidate isolated from any active
/// document: the session never takes an active document, and the candidate is only handed
/// over by <see cref="Accept"/>. A completion that arrives after the session was closed or
/// superseded is discarded and cannot surface, and its document is never exposed.
/// </summary>
public sealed class WorldBuilderGeospatialImportSession : IDisposable
{
    private readonly Func<
        WorldBuilderGeospatialImportOptions,
        CancellationToken,
        IProgress<GeospatialImportProgress>?,
        WorldBuilderGeospatialImportResult> _runner;

    private readonly object _lock = new();

    private int _generation;

    private GeospatialImportSessionState _state = GeospatialImportSessionState.Idle;

    private bool _isRunning;

    private bool _isClosed;

    private WorldBuilderGeospatialImportResult? _result;

    private Exception? _fault;

    private CancellationTokenSource? _source;

    private TaskCompletionSource<GeospatialImportSessionState>? _completionSource;

    /// <summary>Builds a session over the default importer; a supplied runner replaces it.</summary>
    /// <param name="runner">Test seam; null uses the default, which calls <see cref="WorldBuilderGeospatialImporter.Run"/>.</param>
    public WorldBuilderGeospatialImportSession(
        Func<
            WorldBuilderGeospatialImportOptions,
            CancellationToken,
            IProgress<GeospatialImportProgress>?,
            WorldBuilderGeospatialImportResult>? runner = null)
    {
        _runner = runner ?? ((options, token, progress) => WorldBuilderGeospatialImporter.Run(options, token, progress));
    }

    /// <summary>0 before the first Start, then incremented by each Start.</summary>
    public int Generation
    {
        get
        {
            lock (_lock)
            {
                return _generation;
            }
        }
    }

    /// <summary>The current lifecycle state.</summary>
    public GeospatialImportSessionState State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    /// <summary>Whether a run is in flight for the current generation.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _isRunning;
            }
        }
    }

    /// <summary>Whether the session was closed; a closed session starts no further runs.</summary>
    public bool IsClosed
    {
        get
        {
            lock (_lock)
            {
                return _isClosed;
            }
        }
    }

    /// <summary>
    /// The completed, non-discarded result: null while running, before any run, after the
    /// candidate was handed over or dropped, and after Close discarded it.
    /// </summary>
    public WorldBuilderGeospatialImportResult? Result
    {
        get
        {
            lock (_lock)
            {
                return _result;
            }
        }
    }

    /// <summary>The runner exception that settled the current run as Failed; null otherwise.</summary>
    public Exception? Fault
    {
        get
        {
            lock (_lock)
            {
                return _fault;
            }
        }
    }

    /// <summary>
    /// The staged document while Previewing, null in every other state: only
    /// <see cref="Accept"/> hands the candidate over.
    /// </summary>
    public EditorMap? Candidate => State == GeospatialImportSessionState.Previewing ? Result?.Document : null;

    /// <summary>
    /// Completes when the current run settles into Previewing, Cancelled or Failed; a run
    /// whose completion is discarded settles into Closed. Null before the first Start.
    /// </summary>
    public Task<GeospatialImportSessionState>? Completion
    {
        get
        {
            lock (_lock)
            {
                return _completionSource?.Task;
            }
        }
    }

    /// <summary>
    /// Schedules the runner on the thread pool with progress forwarded only while the run
    /// is current. Returns false when a run is in flight or the session is closed.
    /// </summary>
    public bool Start(WorldBuilderGeospatialImportOptions options, IProgress<GeospatialImportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        int generation;
        CancellationTokenSource source;
        TaskCompletionSource<GeospatialImportSessionState> completionSource;

        lock (_lock)
        {
            if (_isRunning || _isClosed)
            {
                return false;
            }

            _generation++;
            generation = _generation;
            _isRunning = true;
            _result = null;
            _fault = null;
            _state = GeospatialImportSessionState.Running;
            source = new CancellationTokenSource();
            _source = source;
            completionSource = new TaskCompletionSource<GeospatialImportSessionState>(TaskCreationOptions.RunContinuationsAsynchronously);
            _completionSource = completionSource;
        }

        var adapter = new CurrentRunProgress(this, generation, progress);

        _ = Task.Run(() => Run(generation, options, adapter, source));

        return true;
    }

    /// <summary>
    /// Hands the staged candidate over exactly once: only in Previewing, moving to Accepted
    /// and returning the document; null on any later call or in any other state. The
    /// candidate's undo stack is untouched.
    /// </summary>
    public EditorMap? Accept()
    {
        lock (_lock)
        {
            if (_state != GeospatialImportSessionState.Previewing)
            {
                return null;
            }

            var candidate = _result?.Document;
            _result = null;
            _state = GeospatialImportSessionState.Accepted;

            return candidate;
        }
    }

    /// <summary>Only in Previewing: drops the candidate and moves to Discarded.</summary>
    public bool Discard()
    {
        lock (_lock)
        {
            if (_state != GeospatialImportSessionState.Previewing)
            {
                return false;
            }

            DiscardCandidateLocked();

            return true;
        }
    }

    /// <summary>
    /// Cancels a running run through its token, discards a Previewing candidate, and is a
    /// no-op in every other state.
    /// </summary>
    public void Cancel()
    {
        lock (_lock)
        {
            if (_state == GeospatialImportSessionState.Running)
            {
                _source?.Cancel();
            }
            else if (_state == GeospatialImportSessionState.Previewing)
            {
                DiscardCandidateLocked();
            }
        }
    }

    /// <summary>
    /// Idempotently closes the session: a Previewing candidate is dropped, a running run is
    /// cancelled and its late completion settles stale, and no further runs may start.
    /// </summary>
    public void Close()
    {
        lock (_lock)
        {
            if (_isClosed)
            {
                return;
            }

            _isClosed = true;

            if (_state == GeospatialImportSessionState.Previewing)
            {
                DiscardCandidateLocked();
                _state = GeospatialImportSessionState.Closed;
            }
            else if (_state == GeospatialImportSessionState.Running)
            {
                _source?.Cancel();
            }
        }
    }

    /// <summary>Closes the session.</summary>
    public void Dispose()
    {
        Close();
    }

    private void Run(
        int generation,
        WorldBuilderGeospatialImportOptions options,
        CurrentRunProgress progress,
        CancellationTokenSource source)
    {
        WorldBuilderGeospatialImportResult? result = null;
        Exception? fault = null;

        try
        {
            result = _runner(options, source.Token, progress);
        }
        catch (Exception exception)
        {
            fault = exception;
        }

        Settle(generation, source, result, fault);
    }

    /// <summary>
    /// Settles the run under the lock: a stale completion (closed session or superseded
    /// generation) drops its outcome and completes Closed; otherwise the result is stored,
    /// the state follows the result, and a runner exception settles Failed with the
    /// exception kept on <see cref="Fault"/> instead of being swallowed.
    /// </summary>
    private void Settle(
        int generation,
        CancellationTokenSource source,
        WorldBuilderGeospatialImportResult? result,
        Exception? fault)
    {
        lock (_lock)
        {
            var completionSource = _completionSource;
            source.Dispose();

            if (_isClosed || _generation != generation)
            {
                // A closed session settles Closed; a superseded generation leaves the state
                // to the run that replaced it.
                if (_isClosed)
                {
                    _state = GeospatialImportSessionState.Closed;
                }

                completionSource?.TrySetResult(GeospatialImportSessionState.Closed);

                return;
            }

            _isRunning = false;
            _source = null;

            if (fault is not null)
            {
                _result = null;
                _fault = fault;
                _state = GeospatialImportSessionState.Failed;
                completionSource?.TrySetResult(GeospatialImportSessionState.Failed);

                return;
            }

            var completed = result!;
            _result = completed;
            _state = completed.Success
                ? GeospatialImportSessionState.Previewing
                : completed.Cancelled
                    ? GeospatialImportSessionState.Cancelled
                    : GeospatialImportSessionState.Failed;
            completionSource?.TrySetResult(_state);
        }
    }

    /// <summary>Removes the staged result so the candidate cannot be exposed afterwards.</summary>
    private void DiscardCandidateLocked()
    {
        _result = null;
        _state = GeospatialImportSessionState.Discarded;
    }

    /// <summary>
    /// Forwards notifications to the Start consumer only while its run is current: a closed
    /// session or a superseded generation drops them, so a late run never publishes progress.
    /// </summary>
    private sealed class CurrentRunProgress(
        WorldBuilderGeospatialImportSession session,
        int generation,
        IProgress<GeospatialImportProgress>? consumer) : IProgress<GeospatialImportProgress>
    {
        public void Report(GeospatialImportProgress value)
        {
            lock (session._lock)
            {
                if (session._isClosed || session._generation != generation)
                {
                    return;
                }
            }

            consumer?.Report(value);
        }
    }
}
