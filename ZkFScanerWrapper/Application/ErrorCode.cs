using System.Text.Json;
using System.Text.Json.Serialization;


namespace ZkFScanerWrapper.Application
{
 
    /// <summary>Serializes enums as UPPER_SNAKE_CASE strings (DeviceNotFound -> "DEVICE_NOT_FOUND").</summary>
    public sealed class UpperSnakeEnumConverter<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.SnakeCaseUpper)
        where T : struct, Enum;

    /// <summary>
    /// The stable error vocabulary of the contract. The frontend localizes from these,
    /// so never rename a value once the frontend depends on it.
    /// </summary>
    [JsonConverter(typeof(UpperSnakeEnumConverter<ErrorCode>))]
    public enum ErrorCode
    {
        // Capture failures (sent in the Failed event)
        DeviceNotFound,
        DeviceDisconnected,
        DeviceBusy,
        SdkError,
        CaptureTimeout,
        TooManyAttempts,
        Cancelled,
        TokenExpired,
        TokenInvalid,
        UploadFailed,
        UploadRejected,
        InternalError,

        // Local HTTP API errors (sent in HTTP error bodies)
        InvalidRequest,
        OriginNotAllowed,
        CaptureInProgress,
        SessionNotFound,
        TooManyConnections
    }

    public static class ErrorCodeExtensions
    {
        public static bool IsRetryable(this ErrorCode code) => code switch
        {
            ErrorCode.SdkError or
            ErrorCode.TokenInvalid or
            ErrorCode.UploadRejected or
            ErrorCode.InternalError => false,
            _ => true
        };
    }
}
