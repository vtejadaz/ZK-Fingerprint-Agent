using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace ZkFScanerWrapper.Application
{
    /// <summary>
    /// A validated session identifier. It ends up inside a backend URL path,
    /// so only a tight character set is allowed.
    /// </summary>
    public sealed partial record SessionId
    {
        public string Value { get; }

        private SessionId(string value) => Value = value;

        public static bool TryParse(string? input, [NotNullWhen(true)] out SessionId? id)
        {
            // \z (not $) because $ also matches before a trailing newline.
            if (input is not null && Pattern().IsMatch(input))
            {
                id = new SessionId(input);
                return true;
            }
            id = null;
            return false;
        }

        public override string ToString() => Value;

        [GeneratedRegex(@"^[A-Za-z0-9_-]{8,64}\z", RegexOptions.CultureInvariant)]
        private static partial Regex Pattern();
    }
}
