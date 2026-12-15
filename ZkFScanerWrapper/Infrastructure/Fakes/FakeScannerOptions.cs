using System;
using System.Collections.Generic;
using System.Text;

namespace ZkFScanerWrapper.Infrastructure.Fakes
{
    public enum FakeScenario
    {
        /// <summary>Three clean samples.</summary>
        Success,

        /// <summary>Open() fails: DEVICE_NOT_FOUND.</summary>
        DeviceNotFound,

        /// <summary>Scanner "unplugged" during the 2nd touch: DEVICE_DISCONNECTED.</summary>
        DisconnectMidCapture,

        /// <summary>2nd touch is poor quality, then everything is fine (SampleRejected LOW_QUALITY).</summary>
        LowQualityOnce,

        /// <summary>2nd touch is a different finger, then fine (SampleRejected MISMATCH).</summary>
        WrongFingerOnce,

        /// <summary>No finger ever appears (SAMPLE_TIMEOUT, then CAPTURE_TIMEOUT).</summary>
        NeverFinger,

        /// <summary>Every touch is poor quality (ends in TOO_MANY_ATTEMPTS).</summary>
        AlwaysLowQuality
    }

    public sealed class FakeScannerOptions
    {
        public const string SectionName = "Fake";

        public FakeScenario Scenario { get; set; } = FakeScenario.Success;

        /// <summary>Polls with no finger before the "user" places it (about 0.8 s at 100 ms polling).</summary>
        public int PollsBeforeFinger { get; set; } = 8;

        /// <summary>Polls the finger stays on the sensor (about 0.5 s at 100 ms polling).</summary>
        public int PollsFingerDown { get; set; } = 5;
    }
}
