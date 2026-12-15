using ZkFScanerWrapper.Abstractions;
using ZkFScanerWrapper.Configuration;

namespace ZkFScanerWrapper.Application
{
    /// <summary>
    /// One enrollment. Owns the scanner it is given and disposes it.
    /// RunAsync never throws for expected failures: every outcome ends as exactly one
    /// </summary>
    public sealed class CaptureSession(
        SessionId id,
        BearerToken token,
        IFingerprintScanner scanner,
        IBackendClient backend,
        CaptureOptions options,
        TimeProvider clock,
        ILogger<CaptureSession> logger) : IDisposable
    {
        public const int SamplesRequired = 3;
        private readonly CancellationTokenSource _cancel = new();
        private int _started;

        public SessionId Id => id;
        public CaptureEventLog Events { get; } = new(id, clock);

        /// <summary>Asks the session to stop. Safe to call at any time, any number of times.</summary>
        public void Cancel()
        {
            try { _cancel.Cancel(); }
            catch (ObjectDisposedException) { /* already finished and disposed */ }
        }

        public async Task RunAsync(CancellationToken hostStopping)
        {
            if (Interlocked.Exchange(ref _started, 1) == 1)
                throw new InvalidOperationException("A session can only run once.");

            // ct: user cancel OR host shutdown.  captureCts: ct + the overall capture limit.
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token, hostStopping);
            var ct = linked.Token;
            using var captureCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            captureCts.CancelAfter(TimeSpan.FromSeconds(options.OverallTimeoutSeconds));

            var samples = new List<FingerTemplate>(SamplesRequired);
            FingerTemplate? merged = null;
            CaptureEvent terminal;

            logger.LogInformation("Capture {SessionId} starting", id);

            try
            {
                Emit(CaptureEvent.Started(SamplesRequired));
                ct.ThrowIfCancellationRequested();

                var device = scanner.Open();

                await CollectSamplesAsync(samples, captureCts.Token);

                // ---- capture phase is over: from here on only user cancel / shutdown apply ----
                captureCts.CancelAfter(Timeout.InfiniteTimeSpan);

                Emit(CaptureEvent.Merging());
                merged = scanner.Merge(samples);
                DisposeAll(samples);      // zero raw samples as early as possible
                scanner.Dispose();        // free the device before the (slow) network call

                Emit(CaptureEvent.Uploading());
                await backend.UploadTemplateAsync(id, token, merged, device, SamplesRequired, ct);

                logger.LogInformation("Capture {SessionId} completed", id);
                terminal = CaptureEvent.Completed();
            }
            catch (OperationCanceledException)
            {
                var code = ct.IsCancellationRequested ? ErrorCode.Cancelled
                         : captureCts.IsCancellationRequested ? ErrorCode.CaptureTimeout
                         : ErrorCode.InternalError;   // a stray timeout from a dependency

                logger.LogWarning("Capture {SessionId} stopped: {Code}", id, code);
                terminal = CaptureEvent.Failed(code);
            }
            catch (AgentException ex)
            {
                // ScannerException, BackendException, CaptureFailedException: our own messages.
                var sdkCode = (ex as ScannerException)?.SdkCode;
                logger.LogWarning("Capture {SessionId} failed: {Code} (sdk={SdkCode}) {Message}",
                    id, ex.Code, sdkCode, ex.Message);
                terminal = CaptureEvent.Failed(ex.Code, ex.Message);
            }
            catch (Exception ex)
            {
                // Unknown failure: details go to the local log only, never to the client.
                logger.LogError(ex, "Capture {SessionId} crashed", id);
                terminal = CaptureEvent.Failed(ErrorCode.InternalError);
            }
            finally
            {
                Cleanup(samples, merged);
            }

            // Emitted AFTER cleanup: the device is free by the time anyone sees the end.
            Emit(terminal);
        }

      
        private async Task CollectSamplesAsync(List<FingerTemplate> samples, CancellationToken ct)
        {
            var rejections = 0;

            while (samples.Count < SamplesRequired)
            {
                var step = samples.Count + 1;
                Emit(CaptureEvent.PlaceFinger(step));

                var poll = await WaitForFingerAsync(ct);   // null => no finger within the sample timeout

                FingerTemplate? sample = null;
                RejectionReason? rejected = null;

                if (poll is null)
                {
                    rejected = RejectionReason.SampleTimeout;
                }
                else
                {
                    Emit(CaptureEvent.FingerDetected(step));

                    if (poll.Status == AcquireStatus.LowQuality)
                    {
                        rejected = RejectionReason.LowQuality;
                    }
                    else
                    {
                        sample = poll.Template!;   // ownership is ours from here

                        bool sameFinger;
                        try
                        {
                            sameFinger = samples.Count == 0 ||
                                         scanner.Compare(samples[0], sample) >= options.MatchThreshold;
                        }
                        catch
                        {
                            sample.Dispose();      // never leave an unzeroed sample behind
                            throw;
                        }

                        if (!sameFinger)
                        {
                            sample.Dispose();
                            sample = null;
                            rejected = RejectionReason.Mismatch;
                        }
                    }
                }

                if (rejected is { } reason)
                {
                    rejections++;
                    var attemptsLeft = Math.Max(options.MaxRejections - rejections, 0);
                    Emit(CaptureEvent.SampleRejected(step, reason, attemptsLeft));

                    if (attemptsLeft == 0)
                        throw new CaptureFailedException(ErrorCode.TooManyAttempts,
                            "Too many rejected samples.");

                    // The finger is still on the sensor unless nothing was ever placed.
                    if (reason != RejectionReason.SampleTimeout)
                        await WaitForLiftAsync(ct);

                    continue;
                }

                samples.Add(sample!);
                Emit(CaptureEvent.SampleAccepted(step));

                if (samples.Count < SamplesRequired)
                {
                    Emit(CaptureEvent.LiftFinger(step));
                    await WaitForLiftAsync(ct);
                }
            }
        }

        /// <summary>
        /// Polls until the scanner reports a finger (Captured or LowQuality).
        /// Returns null if the per-sample timeout expires. Overall timeout, user cancel and
        /// shutdown propagate as OperationCanceledException.
        /// </summary>
        private async Task<AcquireResult?> WaitForFingerAsync(CancellationToken ct)
        {
            using var sampleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sampleCts.CancelAfter(TimeSpan.FromSeconds(options.SampleTimeoutSeconds));

            try
            {
                while (true)
                {
                    sampleCts.Token.ThrowIfCancellationRequested();

                    var result = scanner.TryAcquire();
                    if (result.Status != AcquireStatus.NoFinger) return result;

                    await Task.Delay(options.PollIntervalMs, sampleCts.Token);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null;   // only the per-sample timer fired
            }
        }

        /// <summary>
        /// Polls until the finger is lifted. The real SDK keeps returning samples while a finger
        /// rests on the glass, so those are disposed (zeroed) immediately.
        /// </summary>
        private async Task WaitForLiftAsync(CancellationToken ct)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                var result = scanner.TryAcquire();
                result.Template?.Dispose();
                if (result.Status == AcquireStatus.NoFinger) return;

                await Task.Delay(options.PollIntervalMs, ct);
            }
        }

       

        private void Emit(CaptureEvent ev) => Events.Append(ev);

        private static void DisposeAll(List<FingerTemplate> samples)
        {
            foreach (var s in samples) s.Dispose();
            samples.Clear();
        }

        /// <summary>Must never throw: a failure here would leave the event stream without an ending.</summary>
        private void Cleanup(List<FingerTemplate> samples, FingerTemplate? merged)
        {
            try { DisposeAll(samples); } catch (Exception ex) { logger.LogError(ex, "Sample cleanup failed"); }
            try { merged?.Dispose(); } catch (Exception ex) { logger.LogError(ex, "Template cleanup failed"); }
            try { scanner.Dispose(); } catch (Exception ex) { logger.LogError(ex, "Scanner release failed"); }
        }

        public void Dispose() => _cancel.Dispose();
    }
}
