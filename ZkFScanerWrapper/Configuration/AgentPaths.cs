namespace ZkFScanerWrapper.Configuration
{
    public static class AgentPaths
    {
        /// <summary>Per-user folder, so other Windows users can't read it.</summary>
        public static string LogDirectory { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ZkAgent", "logs");
    }
}
