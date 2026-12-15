using System.Security.Cryptography;
using ZkFScanerWrapper.Abstractions;
using ZkFScanerWrapper.Application;

namespace ZkFScanerWrapper.Infrastructure.Fakes
{
    public sealed class FakeScanner(FakeScannerOptions options) : IFingerprintScanner
    {
        private const string TemplateFormat = "fake-v1";
        private const int TemplateSize = 512;
        private const byte NormalFinger = 1;
        private const byte OtherFinger = 2;

        private enum Phase { Waiting, FingerDown }

        private bool _isOpen;
        private Phase _phase = Phase.Waiting;
        private int _polls;
        private int _touch;   // 1-based count of finger placements so far

        public DeviceInfo Open()
        {
            if (options.Scenario == FakeScenario.DeviceNotFound)
                throw new ScannerException(ErrorCode.DeviceNotFound, "Fake: no device connected.");

            _isOpen = true;
            return new DeviceInfo("FakeScanner", "FAKE-0001");
        }

        public AcquireResult TryAcquire()
        {
            EnsureOpen();

            if (options.Scenario == FakeScenario.NeverFinger)
                return AcquireResult.NoFinger();

            if (_phase == Phase.Waiting)
            {
                _polls++;
                if (_polls < options.PollsBeforeFinger)
                    return AcquireResult.NoFinger();

                // The "user" places a finger on this poll.
                _phase = Phase.FingerDown;
                _polls = 0;
                _touch++;
            }

            _polls++;
            if (_polls > options.PollsFingerDown)
            {
                // The "user" lifts the finger.
                _phase = Phase.Waiting;
                _polls = 0;
                return AcquireResult.NoFinger();
            }

            return ResultForCurrentTouch();
        }

        public int Compare(FingerTemplate a, FingerTemplate b)
        {
            EnsureOpen();
            // First byte identifies the "finger": same finger = high score, different = low.
            return a.AsSpan()[0] == b.AsSpan()[0] ? 90 : 10;
        }

        public FingerTemplate Merge(IReadOnlyList<FingerTemplate> samples)
        {
            EnsureOpen();
            if (samples.Count != 3)
                throw new ArgumentException("Merge requires exactly 3 samples.", nameof(samples));

            return CreateTemplate(samples[0].AsSpan()[0]);
        }

        public void Dispose() => _isOpen = false;


        private AcquireResult ResultForCurrentTouch()
        {
            var scenario = options.Scenario;

            if (scenario == FakeScenario.DisconnectMidCapture && _touch == 2)
                throw new ScannerException(ErrorCode.DeviceDisconnected, "Fake: device unplugged.");

            if (scenario == FakeScenario.AlwaysLowQuality ||
                (scenario == FakeScenario.LowQualityOnce && _touch == 2))
                return AcquireResult.LowQuality();

            var finger = scenario == FakeScenario.WrongFingerOnce && _touch == 2
                ? OtherFinger
                : NormalFinger;

            return AcquireResult.Captured(CreateTemplate(finger));
        }

        private static FingerTemplate CreateTemplate(byte fingerId)
        {
            // Random content, so nothing here ever resembles a real template. Zero our local copy.
            Span<byte> buffer = stackalloc byte[TemplateSize];
            RandomNumberGenerator.Fill(buffer);
            buffer[0] = fingerId;

            var template = FingerTemplate.CopyFrom(buffer, TemplateFormat);
            CryptographicOperations.ZeroMemory(buffer);
            return template;
        }

        private void EnsureOpen()
        {
            if (!_isOpen) throw new InvalidOperationException("Scanner is not open.");
        }
    }
}
