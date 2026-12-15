namespace ZkFScanerWrapper.Infrastructure.Zk
{
    internal static class ZkSdkGate
    {
        public static readonly SemaphoreSlim Instance = new(1, 1);
    }
}
