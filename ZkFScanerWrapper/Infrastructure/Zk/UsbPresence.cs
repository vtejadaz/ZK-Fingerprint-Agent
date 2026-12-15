using System.Management;

namespace ZkFScanerWrapper.Infrastructure.Zk
{
    internal static class UsbPresence
    {
        private const string VendorId = "1B55";   // ZKTeco. Verify in Device Manager > Hardware Ids.

        /// <summary>true = present, false = gone, null = could not check (never treated as "gone").</summary>
        public static bool? IsZkDevicePresent()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    $@"SELECT PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\VID_{VendorId}%'");
                using var results = searcher.Get();
                return results.Count > 0;
            }
            catch
            {
                return null;   // WMI unavailable: don't invent a disconnect
            }
        }
    }
}
