using libzkfpcsharp;
using ZkFScanerWrapper.Abstractions;

namespace ZkFScanerWrapper.Infrastructure.Zk
{
    public sealed class ZkDeviceProbe(TimeProvider clock, ILogger<ZkDeviceProbe> logger) : IDeviceProbe
    {
        private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(2);

        private readonly object _sync = new();
        private bool _last;
        private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;

        public bool IsDeviceConnected()
        {
            lock (_sync)
            {
                var now = clock.GetUtcNow();
                if (now - _checkedAt < CacheFor) return _last;

                if (!ZkSdkGate.Instance.Wait(0)) return _last;   // a session is using the SDK

                try
                {
                    _last = Probe();
                    _checkedAt = now;
                }
                finally
                {
                    ZkSdkGate.Instance.Release();
                }

                return _last;
            }
        }

        private bool Probe()
        {
            var initialized = false;
            try
            {
                var ret = zkfp2.Init();
                if (ret != ZkError.Ok && ret != ZkError.AlreadyInit) return false;
                initialized = true;

                return zkfp2.GetDeviceCount() > 0;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Device probe failed");
                return false;
            }
            finally
            {
                if (initialized)
                {
                    try { zkfp2.Terminate(); }
                    catch (Exception ex) { logger.LogWarning(ex, "Probe Terminate failed"); }
                }
            }
        }
    }
}
