using Microsoft.Extensions.Options;
using ZkFScanerWrapper.Abstractions;
using ZkFScanerWrapper.Configuration;

namespace ZkFScanerWrapper.Application
{
    public enum StartOutcome
    {
        Started,        // new session is running
        AlreadyExists,  // same id already known (idempotent retry): 202 again
        Busy            // a DIFFERENT session is active: 409
    }

    /// <summary>For Busy, SessionId is the id of the session that is blocking.</summary>
    public readonly record struct StartResult(StartOutcome Outcome, SessionId SessionId);

    public enum CancelOutcome { Cancelling, AlreadyFinished, NotFound }

    public sealed class CaptureSessionManager(
        IScannerFactory scanners,
        IBackendClient backend,
        IOptions<AgentOptions> options,
        TimeProvider clock,
        ILoggerFactory loggerFactory) : IAsyncDisposable
    {
        /// <summary>Memory guard: finished sessions kept for SSE replay never exceed this.</summary>
        private const int MaxRetainedSessions = 32;

        private sealed record Entry(CaptureSession Session, Task Run, DateTimeOffset CreatedAt);

        private readonly object _gate = new();
        private readonly Dictionary<string, Entry> _sessions = new();
        private readonly CancellationTokenSource _shutdown = new();
        private readonly ILogger _logger = loggerFactory.CreateLogger<CaptureSessionManager>();
        private bool _disposed;

        private CaptureOptions CaptureOptions => options.Value.Capture;

        public StartResult Start(SessionId id, BearerToken token)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                // Idempotent: a retry of the same id never starts a second run
                // and never replaces the token of the first request.
                if (_sessions.TryGetValue(id.Value, out var existing))
                    return new(StartOutcome.AlreadyExists, existing.Session.Id);

                var active = FindActive();
                if (active is not null)
                    return new(StartOutcome.Busy, active.Session.Id);

                EvictOldestFinishedIfFull();

                var session = new CaptureSession(
                    id, token, scanners.Create(), backend, CaptureOptions, clock,
                    loggerFactory.CreateLogger<CaptureSession>());

                var run = Task.Run(() => RunAsync(session));
                _sessions[id.Value] = new Entry(session, run, clock.GetUtcNow());
                _ = RetireAsync(session, run);   // never throws, see below

                _logger.LogInformation("Session {SessionId} accepted", id);
                return new(StartOutcome.Started, id);
            }
        }

        public CancelOutcome Cancel(SessionId id)
        {
            Entry? entry;
            lock (_gate) { _sessions.TryGetValue(id.Value, out entry); }

            if (entry is null) return CancelOutcome.NotFound;
            if (entry.Session.Events.IsCompleted) return CancelOutcome.AlreadyFinished;

            entry.Session.Cancel();
            return CancelOutcome.Cancelling;
        }

        /// <summary>The event log for SSE, or null if the session is unknown or already expired.</summary>
        public CaptureEventLog? FindEvents(SessionId id)
        {
            lock (_gate)
                return _sessions.TryGetValue(id.Value, out var entry) ? entry.Session.Events : null;
        }

        /// <summary>For GET /v1/status.</summary>
        public SessionId? ActiveSessionId
        {
            get { lock (_gate) return FindActive()?.Session.Id; }
        }

        // ---------------------------------------------------------------------------------
        // Background work
        // ---------------------------------------------------------------------------------

        private async Task RunAsync(CaptureSession session)
        {
            try
            {
                await session.RunAsync(_shutdown.Token);
            }
            catch (Exception ex)
            {
                // CaptureSession.RunAsync is built never to throw. If it somehow does,
                // the SSE stream must still get an ending.
                _logger.LogError(ex, "Session {SessionId} run crashed", session.Id);
                session.Events.Append(CaptureEvent.Failed(ErrorCode.InternalError));
            }
        }

        /// <summary>After the run ends, keeps the session for replay, then forgets it.</summary>
        private async Task RetireAsync(CaptureSession session, Task run)
        {
            try
            {
                await run;   // RunAsync above never faults
                var retention = TimeSpan.FromSeconds(CaptureOptions.SessionRetentionSeconds);
                await Task.Delay(retention, clock, _shutdown.Token);
            }
            catch (OperationCanceledException)
            {
                // Shutting down: drop it now.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Retiring session {SessionId} failed", session.Id);
            }
            finally
            {
                Remove(session.Id);
            }
        }


        // Helpers (callers of Find/Evict must hold _gate)

        private Entry? FindActive() =>
            _sessions.Values.FirstOrDefault(e => !e.Session.Events.IsCompleted);

        private void EvictOldestFinishedIfFull()
        {
            if (_sessions.Count < MaxRetainedSessions) return;

            var oldest = _sessions.Values
                .Where(e => e.Session.Events.IsCompleted)
                .OrderBy(e => e.CreatedAt)
                .FirstOrDefault();

            if (oldest is null) return;
            _sessions.Remove(oldest.Session.Id.Value);
            oldest.Session.Dispose();
        }

        private void Remove(SessionId id)
        {
            Entry? entry;
            lock (_gate)
            {
                if (!_sessions.Remove(id.Value, out entry)) return;   // already evicted
            }
            entry.Session.Dispose();
        }

        // Shutdown

        public async ValueTask DisposeAsync()
        {
            Task[] runs;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                runs = _sessions.Values.Select(e => e.Run).ToArray();
            }

            _shutdown.Cancel();   // running sessions end as CANCELLED and release the device

            try
            {
                await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("Shutdown: a session did not stop within 5 seconds");
            }

            // _shutdown is intentionally not disposed: late retire tasks may still read its
            // token, and a CTS without timers holds no resources.
        }
    }
}
