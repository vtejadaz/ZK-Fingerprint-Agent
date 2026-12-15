using ZkFScanerWrapper.Abstractions;
using ZkFScanerWrapper.Application;

namespace ZkFScanerWrapper.Infrastructure.Fakes
{
    /// <summary>DEVELOPMENT ONLY. Pretends to upload so the full flow can be tested without a backend.</summary>
    public sealed class FakeBackendClient(ILogger<FakeBackendClient> logger) : IBackendClient
    {
        public async Task UploadTemplateAsync(
            SessionId sessionId, BearerToken token, FingerTemplate template,
            DeviceInfo device, int samplesUsed, CancellationToken ct)
        {
            logger.LogWarning("DEV ONLY: upload skipped for {SessionId} ({Template})", sessionId, template);
            await Task.Delay(300, ct);
        }
    }
}
