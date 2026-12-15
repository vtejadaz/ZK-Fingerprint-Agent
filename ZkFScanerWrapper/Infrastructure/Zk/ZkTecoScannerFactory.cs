using ZkFScanerWrapper.Abstractions;

namespace ZkFScanerWrapper.Infrastructure.Zk
{
    public sealed class ZkTecoScannerFactory(ILoggerFactory loggerFactory) : IScannerFactory
    {
        public IFingerprintScanner Create() => new ZkTecoScanner(loggerFactory.CreateLogger<ZkTecoScanner>());
    }
}
