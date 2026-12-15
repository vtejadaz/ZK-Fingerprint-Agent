namespace ZkFScanerWrapper.Infrastructure.Zk
{
    internal static class ZkError
    {
        public const int Ok = 0;
        public const int AlreadyInit = 1;
        public const int NoDevice = -3;
        public const int InvalidHandle = -7;
        public const int Capture = -8;      // normal "no finger on the sensor yet"
        public const int ExtractFp = -9;    // finger seen, but features could not be extracted
        public const int NotOpened = -23;
        public const int NotInit = -24;
    }
}
