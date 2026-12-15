namespace ZkFScanerWrapper.Abstractions
{
    /// <summary>
    /// Creates a NEW, unopened scanner for each session. The session owns it and disposes it.
    /// </summary>
    public interface IScannerFactory
    {
        IFingerprintScanner Create();

    }
}
