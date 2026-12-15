using System.ComponentModel.DataAnnotations;

namespace ZkFScanerWrapper.Configuration
{
    public sealed class AgentOptions
    {
        public const string SectionName = "Agent";

        /// <summary>Where templates are uploaded. Read from config, never from a request.</summary>
        [Required, Url]
        public string BackendBaseUrl { get; set; } = "";

        /// <summary>Exact origins allowed to call the local API (scheme + host + port).</summary>
        [MinLength(1)]
        public string[] AllowedOrigins { get; set; } = [];

        /// <summary>First port to try. If taken, we try the next ones.</summary>
        [Range(1024, 65535)]
        public int Port { get; set; } = 5199;

        /// <summary>How many extra ports to try after the first (Port .. Port + N).</summary>
        [Range(0, 10)]
        public int PortFallbackCount { get; set; } = 4;

        [Required, ValidateObjectMembers]
        public CaptureOptions Capture { get; set; } = new();

        [Required, ValidateObjectMembers]
        public UploadOptions Upload { get; set; } = new();
    }

    public sealed class CaptureOptions
    {
        [Range(1, 5)]
        public int DefaultSamplesRequired { get; set; } = 3;

        [Range(5, 60)]
        public int SampleTimeoutSeconds { get; set; } = 15;

        [Range(30, 600)]
        public int OverallTimeoutSeconds { get; set; } = 120;

        /// <summary>Total rejected samples allowed before TOO_MANY_ATTEMPTS.</summary>
        [Range(1, 20)]
        public int MaxRejections { get; set; } = 5;

        /// <summary>Minimum similarity score between samples. Tune with your real device.</summary>
        [Range(1, 100)]
        public int MatchThreshold { get; set; } = 60;

        /// <summary>How often we poll the scanner for a finger.</summary>
        [Range(50, 500)]
        public int PollIntervalMs { get; set; } = 100;

        /// <summary>How long a finished session stays queryable (SSE replay).</summary>
        [Range(10, 600)]
        public int SessionRetentionSeconds { get; set; } = 60;
    }

    public sealed class UploadOptions
    {
        [Range(0, 5)]
        public int MaxRetries { get; set; } = 2;

        [Range(100, 10000)]
        public int RetryDelayMs { get; set; } = 500;

        [Range(5, 120)]
        public int TimeoutSeconds { get; set; } = 30;
    }
}
