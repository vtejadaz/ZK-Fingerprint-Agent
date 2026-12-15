using Microsoft.Extensions.Options;
using ZkFScanerWrapper.Abstractions;

namespace ZkFScanerWrapper.Infrastructure.Fakes
{
    public sealed class FakeDeviceProbe(IOptionsMonitor<FakeScannerOptions> options) : IDeviceProbe
    {
        public bool IsDeviceConnected() => options.CurrentValue.Scenario != FakeScenario.DeviceNotFound;
    }
}
