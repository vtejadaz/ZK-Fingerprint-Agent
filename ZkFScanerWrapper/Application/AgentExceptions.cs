using System;
using System.Collections.Generic;
using System.Text;

namespace ZkFScanerWrapper.Application
{
    /// <summary>
    /// Base for expected failures that map to a contract ErrorCode.
    /// The session catches this one type and turns it into a Failed event.
    /// </summary>
    public abstract class AgentException(ErrorCode code, string message, Exception? inner = null)
        : Exception(message, inner)
    {
        public ErrorCode Code { get; } = code;
    }

    /// <summary>Thrown by IFingerprintScanner implementations. The raw SDK code is for logs only.</summary>
    public sealed class ScannerException(ErrorCode code, string message, int? sdkCode = null, Exception? inner = null)
        : AgentException(code, message, inner)
    {
        public int? SdkCode { get; } = sdkCode;
    }

    /// <summary>Thrown by IBackendClient implementations.</summary>
    public sealed class BackendException(ErrorCode code, string message, Exception? inner = null)
        : AgentException(code, message, inner);


    /// <summary>Thrown by the session itself for failures it detects (e.g. too many rejections).</summary>
    public sealed class CaptureFailedException(ErrorCode code, string message)
        : AgentException(code, message);
}
