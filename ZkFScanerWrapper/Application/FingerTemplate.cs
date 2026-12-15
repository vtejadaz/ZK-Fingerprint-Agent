
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ZkFScanerWrapper.Application
{
    /// <summary>
    /// Biometric template held in a pinned buffer and zeroed on Dispose.
    /// OWNERSHIP RULE: whoever receives a FingerTemplate from a method owns it and must dispose it.
    /// </summary>
    public sealed class FingerTemplate : IDisposable
    {
        private byte[]? _data;

        public string Format { get; }
        public int Length { get; }

        private FingerTemplate(byte[] data, string format)
        {
            _data = data;
            Format = format;
            Length = data.Length;
        }

        /// <summary>
        /// Copies the source into a pinned buffer. The caller remains responsible for
        /// zeroing its own source buffer (see CryptographicOperations.ZeroMemory).
        /// </summary>
        public static FingerTemplate CopyFrom(ReadOnlySpan<byte> source, string format)
        {
            if (source.IsEmpty) throw new ArgumentException("Template is empty.", nameof(source));
            ArgumentException.ThrowIfNullOrWhiteSpace(format);

            //var buffer = new byte[source.Length];
            //source.CopyTo(buffer);
            //var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            //return new FingerTemplate(buffer, format, handle);
            var buffer = GC.AllocateArray<byte>(source.Length, pinned: true);
            source.CopyTo(buffer);
            return new FingerTemplate(buffer, format);
        }

        public ReadOnlySpan<byte> AsSpan() => Data;
        public ReadOnlyMemory<byte> AsMemory() => Data;

        private byte[] Data => _data ?? throw new ObjectDisposedException(nameof(FingerTemplate));

        public void Dispose()
        {
            var data = Interlocked.Exchange(ref _data, null);
            if (data is not null) CryptographicOperations.ZeroMemory(data);
        }

        // No ToArray(), no serialization, no value-based equality. A safe ToString only.
        public override string ToString() => $"FingerTemplate({Format}, {Length} bytes)";
    }
}
