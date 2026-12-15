using Microsoft.Extensions.Options;
using ZkFScanerWrapper.Abstractions;

namespace ZkFScanerWrapper.Infrastructure.Fakes
{
    /// <summary>
    /// Reads the CURRENT options per session, so editing appsettings.Development.json
    /// changes the scenario of the next capture with no restart.
    /// </summary>
    public sealed class FakeScannerFactory(IOptionsMonitor<FakeScannerOptions> options) : IScannerFactory
    {
        public IFingerprintScanner Create() => new FakeScanner(options.CurrentValue);
    }
}
