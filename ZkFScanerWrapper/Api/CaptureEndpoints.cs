using Microsoft.AspNetCore.Http.Features;
using System.Globalization;
using System.Text.Json;
using ZkFScanerWrapper.Abstractions;
using ZkFScanerWrapper.Application;
using ZkFScanerWrapper.Configuration;

namespace ZkFScanerWrapper.Api
{
    public static class CaptureEndpoints
    {
        private const int MaxBodyBytes = 8 * 1024;
        private const int MaxStreams = 8;
        private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(15);

        // Process-wide on purpose: the agent has one API surface and one process.
        private static int _openStreams;

        public static void MapLocalApi(this IEndpointRouteBuilder app)
        {
            var v1 = app.MapGroup("/v1");
            v1.MapGet("/status", GetStatus);
            v1.MapPost("/captures", StartCapture);
            v1.MapDelete("/captures/{sessionId}", CancelCapture);
            v1.MapGet("/captures/{sessionId}/events", StreamEvents);
        }



        private static IResult GetStatus(CaptureSessionManager manager, IDeviceProbe probe)
        {
            var busy = manager.ActiveSessionId is not null;

            // While busy the device is in use by us, so we never touch the SDK from here.
            var connected = busy || probe.IsDeviceConnected();

            return Results.Json(
                new StatusResponse(AgentInfo.Version, 1, busy ? "Busy" : "Idle",
                    new DeviceStatus(connected ? "Connected" : "Disconnected")),
                ContractJson.Options);
        }


        private static async Task<IResult> StartCapture(HttpContext ctx, CaptureSessionManager manager)
        {
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = MaxBodyBytes;

            if (!ctx.Request.HasJsonContentType())
                return ApiErrors.Error(StatusCodes.Status415UnsupportedMediaType, ErrorCode.InvalidRequest);

            StartCaptureRequest? body;
            try
            {
                body = await ctx.Request.ReadFromJsonAsync<StartCaptureRequest>(
                    ContractJson.Options, ctx.RequestAborted);
            }
            catch (JsonException)
            {
                return ApiErrors.Error(StatusCodes.Status400BadRequest, ErrorCode.InvalidRequest);
            }
            catch (BadHttpRequestException ex)   // e.g. body over the size limit (413)
            {
                return ApiErrors.Error(ex.StatusCode, ErrorCode.InvalidRequest);
            }

            // Parse once, at the edge. Everything after this handles validated types only.
            if (!SessionId.TryParse(body?.SessionId, out var id) ||
                !BearerToken.TryParse(body?.Token, out var token))
                return ApiErrors.Error(StatusCodes.Status400BadRequest, ErrorCode.InvalidRequest);

            var result = manager.Start(id, token);

            return result.Outcome switch
            {
                StartOutcome.Started or StartOutcome.AlreadyExists =>
                    Results.Json(
                        new StartCaptureResponse(id.Value, $"/v1/captures/{id.Value}/events"),
                        ContractJson.Options, statusCode: StatusCodes.Status202Accepted),

                _ => ApiErrors.Error(StatusCodes.Status409Conflict, ErrorCode.CaptureInProgress)
            };
        }


        private static IResult CancelCapture(string sessionId, CaptureSessionManager manager)
        {
            // A malformed id looks exactly like an unknown one.
            if (!SessionId.TryParse(sessionId, out var id)) return NotFound();

            return manager.Cancel(id) switch
            {
                CancelOutcome.Cancelling => Results.Accepted(),
                CancelOutcome.AlreadyFinished => Results.NoContent(),
                _ => NotFound()
            };
        }


        private static async Task<IResult> StreamEvents(
            string sessionId,
            HttpContext ctx,
            CaptureSessionManager manager,
            IHostApplicationLifetime lifetime)
        {
            if (!SessionId.TryParse(sessionId, out var id) || manager.FindEvents(id) is not { } log)
                return NotFound();

            if (!TryReadLastEventId(ctx.Request, out var afterSequence))
                return ApiErrors.Error(StatusCodes.Status400BadRequest, ErrorCode.InvalidRequest);

            if (Interlocked.Increment(ref _openStreams) > MaxStreams)
            {
                Interlocked.Decrement(ref _openStreams);
                return ApiErrors.Error(StatusCodes.Status429TooManyRequests, ErrorCode.TooManyConnections);
            }

            // Ends when the browser disconnects OR the agent is shutting down.
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(
                ctx.RequestAborted, lifetime.ApplicationStopping);
            var ct = cts.Token;

            ctx.Response.ContentType = "text/event-stream";
            ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            // The heartbeat and the event loop both write, so writes are serialized.
            using var writeLock = new SemaphoreSlim(1, 1);

            async Task SendAsync(string text)
            {
                await writeLock.WaitAsync(ct);
                try
                {
                    await ctx.Response.WriteAsync(text, ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
                finally { writeLock.Release(); }
            }

            try
            {
                await SendAsync(": connected\n\n");   // sends the headers right away

                using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var heartbeat = Task.Run(async () =>
                {
                    using var timer = new PeriodicTimer(HeartbeatInterval);
                    while (await timer.WaitForNextTickAsync(heartbeatCts.Token))
                        await SendAsync(": ping\n\n");
                }, heartbeatCts.Token);

                try
                {
                    // Replays history, then live events, and ends after the terminal event.
                    await foreach (var ev in log.ReadFromAsync(afterSequence, ct))
                        await SendAsync(Format(ev));
                }
                finally
                {
                    heartbeatCts.Cancel();
                    try { await heartbeat; }
                    catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                // Client left or the agent is stopping: normal.
            }
            finally
            {
                Interlocked.Decrement(ref _openStreams);
            }

            return Results.Empty;
        }

        /// <summary>
        /// The JSON is a single line (compact, newlines escaped), so event data can never
        /// inject extra SSE fields. Type is the enum name, e.g. "SampleAccepted".
        /// </summary>
        private static string Format(CaptureEvent ev) =>
            $"id: {ev.Sequence}\nevent: {ev.Type}\ndata: {JsonSerializer.Serialize(ev, ContractJson.Options)}\n\n";

        /// <summary>Missing header = from the start. Present but not a small number = invalid.</summary>
        private static bool TryReadLastEventId(HttpRequest request, out int sequence)
        {
            sequence = 0;
            var raw = request.Headers["Last-Event-ID"];
            if (raw.Count == 0 || string.IsNullOrEmpty(raw[0])) return true;

            return raw.Count == 1 &&
                   int.TryParse(raw[0], NumberStyles.None, CultureInfo.InvariantCulture, out sequence) &&
                   sequence <= CaptureEventLog.MaxEvents;
        }

        private static IResult NotFound() =>
            ApiErrors.Error(StatusCodes.Status404NotFound, ErrorCode.SessionNotFound);


        /// <summary>A class with a fixed ToString so the token can't be printed by accident.</summary>
        private sealed class StartCaptureRequest
        {
            public string? SessionId { get; set; }
            public string? Token { get; set; }
            public override string ToString() => nameof(StartCaptureRequest);
        }

        private sealed record StartCaptureResponse(string SessionId, string EventsUrl);
        private sealed record StatusResponse(string AgentVersion, int ApiVersion, string State, DeviceStatus Device);
        private sealed record DeviceStatus(string State);
    }
}
