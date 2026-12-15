using System.Runtime.CompilerServices;

namespace ZkFScanerWrapper.Application
{
    /// <summary>
    /// Append-only, replayable event history for ONE capture session.
    /// One writer (the session), any number of readers (SSE connections). Thread-safe.
    /// Sequence numbers start at 1 and increase by 1, so Sequence == the SSE "id:".
    /// </summary>
    public sealed class CaptureEventLog(SessionId sessionId, TimeProvider clock)
    {
        /// <summary>Safety cap. The last slot is reserved for the terminal event.</summary>
        public const int MaxEvents = 200;

        private readonly object _gate = new();
        private readonly List<CaptureEvent> _events = [];
        private TaskCompletionSource _signal = NewSignal();
        private bool _completed;

        public bool IsCompleted
        {
            get { lock (_gate) return _completed; }
        }

        /// <summary>Stamps and stores the event, then wakes all waiting readers.</summary>
        public void Append(CaptureEvent ev)
        {
            TaskCompletionSource toWake;

            lock (_gate)
            {
                if (_completed) return;   // contract: nothing after a terminal event

                // Keep the last slot free so a terminal event always fits.
                if (!ev.IsTerminal && _events.Count >= MaxEvents - 1) return;

                _events.Add(ev with
                {
                    SessionId = sessionId.Value,
                    Sequence = _events.Count + 1,
                    Timestamp = clock.GetUtcNow()
                });

                if (ev.IsTerminal) _completed = true;

                toWake = _signal;
                _signal = NewSignal();   // readers arriving later wait on a fresh signal
            }

            toWake.TrySetResult();       // wake outside the lock
        }

        /// <summary>
        /// Yields every event with Sequence greater than <paramref name="afterSequence"/>
        /// (0 = from the start), then keeps yielding live events. Ends after the terminal
        /// event, or throws OperationCanceledException when the reader disconnects.
        /// </summary>
        public async IAsyncEnumerable<CaptureEvent> ReadFromAsync(
            int afterSequence,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            var next = Math.Max(afterSequence, 0);   // events[next] has Sequence next + 1

            while (true)
            {
                CaptureEvent[] batch;
                bool done;
                Task wait;

                // Snapshot + signal captured under ONE lock => no lost wake-ups.
                lock (_gate)
                {
                    batch = next < _events.Count
                        ? _events.GetRange(next, _events.Count - next).ToArray()
                        : [];
                    done = _completed;
                    wait = _signal.Task;
                }

                foreach (var ev in batch)
                {
                    yield return ev;
                    next = ev.Sequence;
                }

                // 'done' was read together with 'batch', so the terminal event is
                // already inside this batch. Nothing more can ever arrive.
                if (done) yield break;

                await wait.WaitAsync(ct);
            }
        }

        private static TaskCompletionSource NewSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
