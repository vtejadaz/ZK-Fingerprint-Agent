using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;

namespace ZkFScanerWrapper.Application
{
    /// <summary>
    /// The short-lived upload token. It can never appear in logs by accident:
    /// ToString() is redacted, and the raw value needs an explicit Reveal() call.
    /// </summary>
    public sealed partial class BearerToken
    {
        private readonly string _value;

        private BearerToken(string value) => _value = value;

        public static bool TryParse(string? input, [NotNullWhen(true)] out BearerToken? token)
        {
            // Allowlist covers JWT / base64url / opaque tokens and excludes whitespace and
            // control characters, which blocks header injection (CR/LF).
            if (input is { Length: >= 16 and <= 4096 } && Pattern().IsMatch(input))
            {
                token = new BearerToken(input);
                return true;
            }
            token = null;
            return false;
        }

        /// <summary>Call only where the Authorization header is built (HttpBackendClient).</summary>
        public string Reveal() => _value;

        public override string ToString() => "[REDACTED]";

        [GeneratedRegex(@"^[A-Za-z0-9\-._~+/]+=*\z", RegexOptions.CultureInvariant)]
        private static partial Regex Pattern();
    }
}
