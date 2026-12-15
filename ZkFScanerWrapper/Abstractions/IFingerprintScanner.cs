using System;
using System.Collections.Generic;
using System.Text;
using ZkFScanerWrapper.Application;

namespace ZkFScanerWrapper.Abstractions
{
    public sealed record DeviceInfo(string Model, string? Serial);

    public enum AcquireStatus { NoFinger, Captured, LowQuality }

    /// <summary>
    /// Result of one poll. Template is non-null ONLY when Status is Captured,
    /// and in that case ownership transfers to the caller (who must dispose it).
    /// </summary>
    public sealed class AcquireResult
    {
        public AcquireStatus Status { get; }
        public FingerTemplate? Template { get; }

        private AcquireResult(AcquireStatus status, FingerTemplate? template)
        {
            Status = status;
            Template = template;
        }

        public static AcquireResult NoFinger() => new(AcquireStatus.NoFinger, null);
        public static AcquireResult LowQuality() => new(AcquireStatus.LowQuality, null);
        public static AcquireResult Captured(FingerTemplate template) => new(AcquireStatus.Captured, template);
    }

    /// <summary>
    /// The ONLY seam to the vendor SDK. Implementations throw ScannerException for device
    /// failures. A finger that is simply not there or poor quality is a return value, not an exception.
    /// Not thread-safe by contract: the session is the only caller, one at a time.
    /// </summary>
    public interface IFingerprintScanner : IDisposable
    {
        /// <summary>Initializes the SDK and opens the device. Throws ScannerException.</summary>
        DeviceInfo Open();

        /// <summary>One non-blocking poll. The caller owns the polling loop and timeouts.</summary>
        AcquireResult TryAcquire();

        /// <summary>Similarity score between two samples (higher means more similar).</summary>
        int Compare(FingerTemplate a, FingerTemplate b);

        /// <summary>Merges exactly 3 samples into one enrollment template. Caller owns the result.</summary>
        FingerTemplate Merge(IReadOnlyList<FingerTemplate> samples);
    }
}
