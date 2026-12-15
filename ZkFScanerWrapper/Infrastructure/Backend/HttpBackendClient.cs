using Microsoft.Extensions.Options;
using System.Net.Http.Headers;
using ZkFScanerWrapper.Abstractions;
using ZkFScanerWrapper.Application;
using ZkFScanerWrapper.Configuration;

namespace ZkFScanerWrapper.Infrastructure.Backend
{
    public sealed class HttpBackendClient : IBackendClient
    {
        private static readonly string AgentVersion =
            typeof(HttpBackendClient).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        private readonly HttpClient _http;
        private readonly UploadOptions _upload;
        private readonly Uri _baseUri;
        private readonly ILogger<HttpBackendClient> _logger;

        public HttpBackendClient(
            HttpClient http,
            IOptions<AgentOptions> options,
            IHostEnvironment environment,
            ILogger<HttpBackendClient> logger)
        {
            _http = http;
            _upload = options.Value.Upload;
            _logger = logger;
            _baseUri = ParseBaseUrl(options.Value.BackendBaseUrl, environment.IsDevelopment());
        }

        public async Task UploadTemplateAsync(
            SessionId sessionId,
            BearerToken token,
            FingerTemplate template,
            DeviceInfo device,
            int samplesUsed,
            CancellationToken ct)
        {
            var url = new Uri(_baseUri, $"enrollment-sessions/{Uri.EscapeDataString(sessionId.Value)}/template");
            var maxAttempts = 1 + _upload.MaxRetries;

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await SendOnceAsync(url, sessionId, token, template, device, samplesUsed, ct);
                    return;
                }
                // UploadFailed is only ever produced for transient problems, so it is the retry signal.
                catch (BackendException ex) when (ex.Code == ErrorCode.UploadFailed && attempt < maxAttempts)
                {
                    _logger.LogWarning("Upload {SessionId} attempt {Attempt}/{Max} failed, retrying",
                        sessionId, attempt, maxAttempts);

                    await Task.Delay(_upload.RetryDelayMs * attempt, ct);   // linear backoff
                }
            }
        }

        private async Task SendOnceAsync(
            Uri url, SessionId sessionId, BearerToken token, FingerTemplate template,
            DeviceInfo device, int samplesUsed, CancellationToken ct)
        {
            // Per-attempt timeout. ct (user cancel / shutdown) stays separate so we can tell them apart.
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(TimeSpan.FromSeconds(_upload.TimeoutSeconds));

            using var request = BuildRequest(url, sessionId, token, template, device, samplesUsed);

            try
            {
                // ResponseHeadersRead: we never need the body, so never download it.
                using var response = await _http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token);

                ThrowIfFailed(response, sessionId);
            }
            catch (HttpRequestException ex)
            {
                // Message intentionally generic; the inner exception stays out of client-facing text.
                throw new BackendException(ErrorCode.UploadFailed, "Network error during upload.", ex);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new BackendException(ErrorCode.UploadFailed, "Upload attempt timed out.");
            }
        }

        private static HttpRequestMessage BuildRequest(
            Uri url, SessionId sessionId, BearerToken token, FingerTemplate template,
            DeviceInfo device, int samplesUsed)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                // Streams straight from the pinned buffer: no copy, no string.
                Content = new ReadOnlyMemoryContent(template.AsMemory())
            };

            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Reveal());
            request.Headers.Add("Idempotency-Key", sessionId.Value);
            request.Headers.Add("X-Template-Format", HeaderSafe(template.Format));
            request.Headers.Add("X-Samples-Used", samplesUsed.ToString(System.Globalization.CultureInfo.InvariantCulture));
            request.Headers.Add("X-Agent-Version", AgentVersion);
            request.Headers.Add("X-Device-Model", HeaderSafe(device.Model));
            if (!string.IsNullOrWhiteSpace(device.Serial))
                request.Headers.Add("X-Device-Serial", HeaderSafe(device.Serial));

            return request;
        }

        private void ThrowIfFailed(HttpResponseMessage response, SessionId sessionId)
        {
            var status = (int)response.StatusCode;
            if (status is >= 200 and <= 299) return;

            _logger.LogWarning("Upload {SessionId} rejected with HTTP {Status}", sessionId, status);

            throw status switch
            {
                401 when HasErrorCode(response, "TOKEN_EXPIRED")
                    => new BackendException(ErrorCode.TokenExpired, "Upload token expired."),

                401 or 403 or 404 or 409 or 410
                    => new BackendException(ErrorCode.TokenInvalid, "Upload token or session not valid."),

                408 or 429 or >= 500
                    => new BackendException(ErrorCode.UploadFailed, $"Backend unavailable (HTTP {status})."),

                >= 300 and <= 399
                    => new BackendException(ErrorCode.UploadRejected, "Unexpected redirect from backend."),

                _ => new BackendException(ErrorCode.UploadRejected, $"Backend rejected the template (HTTP {status}).")
            };
        }

        private static bool HasErrorCode(HttpResponseMessage response, string expected) =>
            response.Headers.TryGetValues("X-Error-Code", out var values) &&
            values.Any(v => string.Equals(v, expected, StringComparison.Ordinal));

        /// <summary>Printable ASCII only, max 64 chars: no CR/LF, no unicode tricks.</summary>
        private static string HeaderSafe(string? value)
        {
            if (string.IsNullOrEmpty(value)) return "unknown";
            var clean = new string(value.Where(c => c is >= ' ' and <= '~').Take(64).ToArray());
            return clean.Length == 0 ? "unknown" : clean;
        }

        private static Uri ParseBaseUrl(string raw, bool isDevelopment)
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                throw new InvalidOperationException("Agent:BackendBaseUrl is not a valid absolute URL.");

            var isHttps = uri.Scheme == Uri.UriSchemeHttps;
            var isDevLoopback = isDevelopment && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
            if (!isHttps && !isDevLoopback)
                throw new InvalidOperationException("Agent:BackendBaseUrl must use HTTPS.");

            if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
                throw new InvalidOperationException(
                    "Agent:BackendBaseUrl must not contain credentials, a query string or a fragment.");

            // A trailing slash is required, or new Uri(base, "relative") drops the last path segment.
            return uri.AbsolutePath.EndsWith('/')
                ? uri
                : new UriBuilder(uri) { Path = uri.AbsolutePath + "/" }.Uri;
        }
    }
}
