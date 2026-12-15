using libzkfpcsharp;
using System.Security.Cryptography;
using ZkFScanerWrapper.Abstractions;
using ZkFScanerWrapper.Application;

namespace ZkFScanerWrapper.Infrastructure.Zk
{
    public sealed class ZkTecoScanner(ILogger<ZkTecoScanner> logger) : IFingerprintScanner
    {
        private const string TemplateFormat = "zkteco-zkfp-v10";
        private const string ModelName = "ZK9500";
        private const int SdkTemplateBuffer = 2048;       
        private const int DisconnectCheckEveryPolls = 10; // about 1 s at 100 ms polling

        private readonly object _sync = new();

        private bool _ownsGate;
        private bool _sdkInitialized;
        private bool _disposed;
        private IntPtr _device = IntPtr.Zero;
        private IntPtr _db = IntPtr.Zero;
        private byte[]? _image;      // width * height, reused and zeroed on every poll
        private byte[]? _capture;    // raw template from the SDK, zeroed on every poll
        private int _polls;



        public DeviceInfo Open()
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_ownsGate) throw new InvalidOperationException("Scanner is already open.");

                // Nobody waits for the SDK: a probe or another session means "busy".
                if (!ZkSdkGate.Instance.Wait(0))
                    throw new ScannerException(ErrorCode.DeviceBusy, "The scanner is in use.");
                _ownsGate = true;

                try
                {
                    return OpenCore();
                }
                catch
                {
                    ReleaseAll();   // a half-open device must never keep the gate or the handle
                    throw;
                }
            }
        }

        private DeviceInfo OpenCore()
        {
            int ret;
            try
            {
                ret = zkfp2.Init();
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                logger.LogError(ex, "ZKTeco SDK could not be loaded (missing driver or wrong bitness?)");
                throw new ScannerException(ErrorCode.SdkError, "The scanner SDK could not be loaded.");
            }

            if (ret != ZkError.Ok && ret != ZkError.AlreadyInit) throw Fail("Init", ret);
            _sdkInitialized = true;

            if (zkfp2.GetDeviceCount() <= 0)
                throw new ScannerException(ErrorCode.DeviceNotFound, "No scanner is connected.");

            var count = zkfp2.GetDeviceCount();
            logger.LogInformation("SDK Init={Init}, devices={Count}", ret, count);
            if (count <= 0)
                throw new ScannerException(ErrorCode.DeviceNotFound, "No scanner is connected.");

            _device = zkfp2.OpenDevice(0);

            if (_device == IntPtr.Zero)
            {
                // The device exists but can't be opened: almost always another app.
                throw new ScannerException(ErrorCode.DeviceBusy, "The scanner could not be opened.");
            }

            var width = ReadIntParameter(1, "GetParameters(width)");
            var height = ReadIntParameter(2, "GetParameters(height)");
            if (width <= 0 || height <= 0 || (long)width * height > 1_000_000)
                throw new ScannerException(ErrorCode.SdkError, "The scanner reported an invalid image size.");

            _image = GC.AllocateArray<byte>(width * height, pinned: true);
            _capture = GC.AllocateArray<byte>(SdkTemplateBuffer, pinned: true);

            _db = zkfp2.DBInit();
            if (_db == IntPtr.Zero) throw Fail("DBInit", 0);

            logger.LogInformation("Scanner opened ({Width}x{Height})", width, height);

            // Serial number: not read yet. Add it after confirming the parameter code with the vendor demo.
            return new DeviceInfo(ModelName, null);
        }

        // ------------------------------------------------------------------ Acquire

        public AcquireResult TryAcquire()
        {
            lock (_sync)
            {
                EnsureOpen();

                if (++_polls % DisconnectCheckEveryPolls == 0 &&
                    (zkfp2.GetDeviceCount() <= 0 || UsbPresence.IsZkDevicePresent() == false))
                {
                    logger.LogWarning("Disconnect detected");
                    throw new ScannerException(ErrorCode.DeviceDisconnected, "The scanner was disconnected.");
                }

                var size = _capture!.Length;
                int ret;

                try
                {
                    ret = zkfp2.AcquireFingerprint(_device, _image!, _capture, ref size);

                    if (ret == ZkError.Ok)
                    {
                        if (size <= 0 || size > _capture.Length)
                            throw new ScannerException(ErrorCode.SdkError, "The scanner returned an invalid template.");

                        return AcquireResult.Captured(
                            FingerTemplate.CopyFrom(_capture.AsSpan(0, size), TemplateFormat));
                    }
                }
                finally
                {
                    // The image and the raw buffer are biometric data: gone after every poll.
                    CryptographicOperations.ZeroMemory(_image);
                    CryptographicOperations.ZeroMemory(_capture);
                }

                switch (ret)
                {
                    case ZkError.Capture:
                        return AcquireResult.NoFinger();

                    case ZkError.ExtractFp:
                        return AcquireResult.LowQuality();

                    case ZkError.InvalidHandle or ZkError.NotOpened or ZkError.NotInit or ZkError.NoDevice:
                        throw new ScannerException(ErrorCode.DeviceDisconnected, "The scanner was disconnected.", ret);

                    default:
                        // Unknown code: fail loudly instead of guessing. The code goes to the log.
                        throw Fail("AcquireFingerprint", ret);
                }
            }
        }

        // ------------------------------------------------------------------ Compare / Merge

        public int Compare(FingerTemplate a, FingerTemplate b)
        {
            lock (_sync)
            {
                EnsureOpen();

                byte[]? x = null, y = null;
                try
                {
                    x = ToSdkBuffer(a);
                    y = ToSdkBuffer(b);

                    var score = zkfp2.DBMatch(_db, x, y);
                    logger.LogInformation("Sample match score {Score}", score);   // tuning aid: lower to Debug later

                    if (score < 0)
                    {
                        // Fail closed: a comparison error can never accept a sample.
                        logger.LogWarning("DBMatch returned error {Code}, treating as no match", score);
                        return 0;
                    }
                    return score;
                }
                finally
                {
                    Zero(x);
                    Zero(y);
                }
            }
        }

        public FingerTemplate Merge(IReadOnlyList<FingerTemplate> samples)
        {
            if (samples.Count != 3)
                throw new ArgumentException("Merge requires exactly 3 samples.", nameof(samples));

            lock (_sync)
            {
                EnsureOpen();

                var inputs = new byte[3][];
                var registered = GC.AllocateArray<byte>(SdkTemplateBuffer, pinned: true);
                try
                {
                    for (var i = 0; i < 3; i++) inputs[i] = ToSdkBuffer(samples[i]);

                    var length = SdkTemplateBuffer;
                    var ret = zkfp2.DBMerge(_db, inputs[0], inputs[1], inputs[2], registered, ref length);
                    if (ret != ZkError.Ok) throw Fail("DBMerge", ret);
                    if (length <= 0 || length > registered.Length)
                        throw new ScannerException(ErrorCode.SdkError, "The scanner returned an invalid template.");

                    return FingerTemplate.CopyFrom(registered.AsSpan(0, length), TemplateFormat);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(registered);
                    foreach (var input in inputs) Zero(input);
                }
            }
        }

        // ------------------------------------------------------------------ Dispose

        /// <summary>Idempotent. Frees everything we hold and gives the SDK gate back.</summary>
        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                ReleaseAll();
            }
        }

        /// <summary>Must never throw, and the gate release must always run. Caller holds _sync.</summary>
        private void ReleaseAll()
        {
            try
            {
                if (_db != IntPtr.Zero) { zkfp2.DBFree(_db); _db = IntPtr.Zero; }
            }
            catch (Exception ex) { logger.LogError(ex, "DBFree failed"); }

            try
            {
                if (_device != IntPtr.Zero) { zkfp2.CloseDevice(_device); _device = IntPtr.Zero; }
            }
            catch (Exception ex) { logger.LogError(ex, "CloseDevice failed"); }

            try
            {
                if (_sdkInitialized) { zkfp2.Terminate(); _sdkInitialized = false; }
            }
            catch (Exception ex) { logger.LogError(ex, "Terminate failed"); }

            Zero(_image);
            Zero(_capture);
            _image = null;
            _capture = null;

            if (_ownsGate)
            {
                _ownsGate = false;
                ZkSdkGate.Instance.Release();
            }
        }

        // ------------------------------------------------------------------ Helpers

        private void EnsureOpen()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_db == IntPtr.Zero) throw new InvalidOperationException("Scanner is not open.");
        }

        private int ReadIntParameter(int code, string operation)
        {
            var buffer = new byte[4];
            var size = buffer.Length;
            var value = 0;

            var ret = zkfp2.GetParameters(_device, code, buffer, ref size);
            if (ret != ZkError.Ok || !zkfp2.ByteArray2Int(buffer, ref value)) throw Fail(operation, ret);
            return value;
        }

        /// <summary>Pads to the 2048 bytes the SDK expects. The caller must zero the result.</summary>
        private static byte[] ToSdkBuffer(FingerTemplate template)
        {
            if (template.Length > SdkTemplateBuffer)
                throw new ScannerException(ErrorCode.SdkError, "Template is larger than the SDK buffer.");

            var buffer = GC.AllocateArray<byte>(SdkTemplateBuffer, pinned: true);
            template.AsSpan().CopyTo(buffer);
            return buffer;
        }

        private static void Zero(byte[]? buffer)
        {
            if (buffer is not null) CryptographicOperations.ZeroMemory(buffer);
        }

        /// <summary>The raw SDK code goes to the log only. The client sees SDK_ERROR.</summary>
        private ScannerException Fail(string operation, int sdkCode)
        {
            logger.LogError("SDK call {Operation} failed with code {SdkCode}", operation, sdkCode);
            return new ScannerException(ErrorCode.SdkError, $"Scanner operation failed ({operation}).", sdkCode);
        }

      
    }
}
