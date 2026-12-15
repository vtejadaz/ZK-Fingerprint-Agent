using ZkFScanerWrapper.Application;

namespace ZkFScanerWrapper.Abstractions
{
    public interface IBackendClient
    {
        /// <summary>
        /// Uploads the merged template. Throws BackendException with a contract ErrorCode:
        /// TOKEN_EXPIRED, TOKEN_INVALID, UPLOAD_FAILED (retryable) or UPLOAD_REJECTED.
        /// The backend URL comes from configuration only, never from the caller.
        /// </summary>
        Task UploadTemplateAsync(
            SessionId sessionId,
            BearerToken token,
            FingerTemplate template,
            DeviceInfo device,
            int samplesUsed,
            CancellationToken ct);
    }
}
