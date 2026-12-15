using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using ZkFScanerWrapper.Configuration;

namespace ZkFScanerWrapper.Api
{
    public sealed class OriginPolicy
    {
        private readonly HashSet<string> _origins = new(StringComparer.Ordinal);

        public OriginPolicy(IOptions<AgentOptions> options, IHostEnvironment environment)
        {
            foreach (var raw in options.Value.AllowedOrigins)
            {
                // "*" or anything that is not a plain absolute URL fails here.
                if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
                    uri.AbsolutePath != "/" || uri.Query.Length > 0 ||
                    uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
                    throw new InvalidOperationException(
                        "Agent:AllowedOrigins must contain only plain origins like https://app.example.com.");

                var isHttps = uri.Scheme == Uri.UriSchemeHttps;
                var isDevLoopback = environment.IsDevelopment()
                                    && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
                if (!isHttps && !isDevLoopback)
                    throw new InvalidOperationException("Agent:AllowedOrigins must use HTTPS.");

                // Same format browsers send in the Origin header (default ports omitted).
                _origins.Add(uri.GetLeftPart(UriPartial.Authority));
            }

            if (_origins.Count == 0)
                throw new InvalidOperationException("Agent:AllowedOrigins must not be empty.");
        }

        /// <summary>Exactly one Origin header, byte-for-byte equal to an allowed origin.</summary>
        public bool IsAllowedOrigin(StringValues origin) =>
            origin.Count == 1 && origin[0] is { } value && _origins.Contains(value);

        /// <summary>Only our own loopback name and the port we are really listening on.</summary>
        public bool IsAllowedHost(HostString host, int localPort) =>
            host.HasValue &&
            (string.Equals(host.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(host.Host, "localhost", StringComparison.OrdinalIgnoreCase)) &&
            host.Port == localPort;
    }                                   
}
