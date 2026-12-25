// Captures microphone audio from one explicitly selected Windows capture
// endpoint (Core Audio / WASAPI, shared mode) into an in-memory mono PCM16
// 16 kHz WAV buffer.
//
// Scope: in-memory capture only. Audio never touches the disk and nothing is
// uploaded. The endpoint is resolved strictly by the exact IMMDevice ID passed
// to Start; the default device is never queried and no other device is used as
// a fallback. The capture thread owns every COM object it creates and releases
// them when it ends (Stop, device failure, the 5-minute cap or Dispose).
//
// API contract:
//   Start(endpointId)  Throws ArgumentNullException/ArgumentException for a
//                      blank ID, InvalidOperationException while a capture
//                      (running or not yet collected by Stop) exists, and
//                      ObjectDisposedException after Dispose. Device problems
//                      do not throw; they are reported through Error.
//   Stop()             Stops the capture thread (bounded wait), releases the
//                      device and returns a mono PCM16 16 kHz WAV containing
//                      whatever was captured. Idempotent; returns an empty
//                      44-byte WAV when no capture is active.
//   Error              Null while all is well; otherwise the first failure
//                      message (thread-safe). Set on device failure, when the
//                      5-minute cap ends the capture, or if the capture thread
//                      does not stop in time.

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public sealed class MicCapture : IDisposable
{
    public const int OutputSampleRate = 16000;
    public const int OutputChannels = 1;
    public const int OutputBitsPerSample = 16;
    public const int MaxDurationSeconds = 300;

    internal const int MaxOutputSamples = OutputSampleRate * MaxDurationSeconds;

    private const int OutputBlockAlign = OutputChannels * OutputBitsPerSample / 8;
    private const int OutputByteRate = OutputSampleRate * OutputBlockAlign;
    private const int CapturePollMs = 10;
    private const int StopJoinTimeoutMs = 5000;
    private const long BufferDurationHns = 1000000; // 100 ms shared-mode engine buffer
    private const string CapMessage = "Recording stopped at the 5-minute limit.";

    // ---- Core Audio interop -------------------------------------------------

    private const int COINIT_MULTITHREADED = 0x0;
    private const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
    private const int CLSCTX_ALL = 0x17;
    private const int DEVICE_STATE_ACTIVE = 0x00000001;
    private const int AUDCLNT_SHAREMODE_SHARED = 0;
    private const uint AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY = 0x1;
    private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
    private const int WAVE_FORMAT_PCM = 1;
    private const int WAVE_FORMAT_IEEE_FLOAT = 3;
    private const int WAVE_FORMAT_EXTENSIBLE = 0xFFFE;

    // WAVEFORMATEX is 18 bytes on the wire; Pack = 1 keeps the trailing ushort
    // fields from being padded out by the default 8-byte packing.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    // WAVEFORMATEXTENSIBLE: WAVEFORMATEX (18 bytes), wValidBitsPerSample (2),
    // dwChannelMask (4), then SubFormat (GUID) at offset 24.
    private const int ExtensibleSubFormatOffset = 24;

    private static readonly Guid KSDATAFORMAT_SUBTYPE_PCM =
        new Guid("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT =
        new Guid("00000003-0000-0010-8000-00AA00389B71");

    // MMDeviceEnumerator coclass.
    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    // Slots appear in native vtable order. Only GetDevice is ever called: the
    // default endpoint slots exist purely to keep the vtable layout correct and
    // are never invoked (no default-device fallback).
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, int role, out IntPtr ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    private enum EDataFlow
    {
        eRender = 0,
        eCapture = 1,
        eAll = 2
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IntPtr ppProperties);
        [PreserveSig] int GetId(out IntPtr ppstrId);
        [PreserveSig] int GetState(out int pdwState);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration,
            long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint numBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags,
            out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, int dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    // ---- State --------------------------------------------------------------

    private sealed class Session
    {
        internal readonly ManualResetEvent StopSignal = new ManualResetEvent(false);
        internal readonly object BufferLock = new object();
        internal readonly MemoryStream Pcm = new MemoryStream();
        internal Thread Worker;
    }

    private readonly object _gate = new object();
    private Session _session;
    private string _endpointId;
    private string _error;
    private bool _disposed;

    /// <summary>
    /// Null unless the current/last capture failed: a device problem, the
    /// 5-minute cap, or a capture thread that did not stop in time. Safe to
    /// read from any thread.
    /// </summary>
    public string Error
    {
        get { return Volatile.Read(ref _error); }
    }

    // ---- Public API ---------------------------------------------------------

    /// <summary>
    /// Begins background capture from the endpoint with exactly this IMMDevice
    /// ID. Device problems surface through <see cref="Error"/> rather than
    /// exceptions.
    /// </summary>
    public void Start(string endpointId)
    {
        if (endpointId == null) throw new ArgumentNullException("endpointId");
        if (endpointId.Trim().Length == 0)
            throw new ArgumentException("An audio endpoint ID is required.", "endpointId");

        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException("MicCapture");
            if (_session != null) throw new InvalidOperationException("Capture is already running.");

            Interlocked.Exchange(ref _error, null);
            _endpointId = endpointId;

            Session session = new Session();
            Thread worker = new Thread(CaptureThread);
            worker.IsBackground = true;
            worker.Name = "MicCapture";
            session.Worker = worker;
            _session = session;
            worker.Start(session);
        }
    }

    /// <summary>
    /// Stops capture (bounded wait), releases the device and returns the
    /// captured audio as a mono PCM16 16 kHz WAV. Safe to call when capture
    /// already ended by itself (error or 5-minute cap) and safe to call again
    /// once stopped; an inactive capture yields an empty 44-byte WAV.
    /// </summary>
    public byte[] Stop()
    {
        Session session;
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException("MicCapture");
            session = _session;
            if (session == null) return BuildWav(new byte[0]);
        }

        StopSession(session);

        lock (_gate)
        {
            if (object.ReferenceEquals(_session, session)) _session = null;
        }
        return SnapshotWav(session);
    }

    public void Dispose()
    {
        Session session;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            session = _session;
        }
        if (session != null)
        {
            StopSession(session);
            lock (_gate)
            {
                if (object.ReferenceEquals(_session, session)) _session = null;
            }
        }
    }

    // ---- Capture thread -----------------------------------------------------

    private void CaptureThread(object state)
    {
        Session session = (Session)state;
        bool comInitialized = false;
        IMMDeviceEnumerator enumerator = null;
        IMMDevice device = null;
        IAudioClient audioClient = null;
        IAudioCaptureClient captureClient = null;
        IntPtr mixFormat = IntPtr.Zero;
        bool audioStarted = false;

        try
        {
            if (session.StopSignal.WaitOne(0)) return;

            int hr = CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED);
            if (hr < 0 && hr != RPC_E_CHANGED_MODE)
            {
                SetError("Could not initialize COM for microphone capture (" + Hex(hr) + ").");
                return;
            }
            comInitialized = hr >= 0;

            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();

            // Exact endpoint only: resolve the caller's ID with GetDevice.
            // There is no default-device or enumeration fallback.
            hr = enumerator.GetDevice(_endpointId, out device);
            if (hr < 0 || device == null)
            {
                SetError(hr < 0
                    ? "The selected microphone is not available (" + Hex(hr) + ")."
                    : "The selected microphone is not available.");
                return;
            }
            if (session.StopSignal.WaitOne(0)) return;

            int deviceState;
            hr = device.GetState(out deviceState);
            if (hr < 0)
            {
                SetError("Could not read the microphone state (" + Hex(hr) + ").");
                return;
            }
            if (deviceState != DEVICE_STATE_ACTIVE)
            {
                SetError("The selected microphone is not active.");
                return;
            }

            Guid iid = typeof(IAudioClient).GUID;
            object activated;
            hr = device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out activated);
            if (hr < 0 || activated == null)
            {
                SetError("Could not activate the selected microphone (" + Hex(hr) + ").");
                return;
            }
            audioClient = (IAudioClient)activated;

            hr = audioClient.GetMixFormat(out mixFormat);
            if (hr < 0 || mixFormat == IntPtr.Zero)
            {
                SetError("Could not read the microphone mix format (" + Hex(hr) + ").");
                return;
            }

            int sampleRate, channels, bitsPerSample;
            bool isFloat;
            if (!TryReadMixFormat(mixFormat, out sampleRate, out channels, out bitsPerSample, out isFloat))
            {
                SetError("The selected microphone uses an unsupported mix format.");
                return;
            }

            Pcm16kResampler resampler;
            try
            {
                resampler = new Pcm16kResampler(sampleRate, channels, bitsPerSample, isFloat);
            }
            catch (Exception ex)
            {
                SetError("The selected microphone uses an unsupported mix format: " + ex.Message);
                return;
            }

            hr = audioClient.Initialize(AUDCLNT_SHAREMODE_SHARED, 0, BufferDurationHns, 0,
                mixFormat, IntPtr.Zero);
            if (hr < 0)
            {
                SetError("Could not initialize shared-mode microphone capture (" + Hex(hr) + ").");
                return;
            }
            CoTaskMemFree(mixFormat);
            mixFormat = IntPtr.Zero;

            iid = typeof(IAudioCaptureClient).GUID;
            object service;
            hr = audioClient.GetService(ref iid, out service);
            if (hr < 0 || service == null)
            {
                SetError("Could not open the microphone capture stream (" + Hex(hr) + ").");
                return;
            }
            captureClient = (IAudioCaptureClient)service;

            if (session.StopSignal.WaitOne(0)) return;

            hr = audioClient.Start();
            if (hr < 0)
            {
                SetError("Could not start microphone capture (" + Hex(hr) + ").");
                return;
            }
            audioStarted = true;

            byte[] packetBuffer = new byte[0];
            int capturedSamples = 0;
            Stopwatch clock = Stopwatch.StartNew();

            while (!session.StopSignal.WaitOne(CapturePollMs))
            {
                bool capReached;
                if (!DrainPackets(captureClient, resampler, session, ref packetBuffer,
                        ref capturedSamples, out capReached))
                {
                    return;
                }
                if (capReached || clock.ElapsedMilliseconds >= MaxDurationSeconds * 1000L)
                {
                    SetError(CapMessage);
                    return;
                }
            }

            // Stop was requested: keep whatever the engine has already buffered.
            bool capAtEnd;
            if (DrainPackets(captureClient, resampler, session, ref packetBuffer,
                    ref capturedSamples, out capAtEnd) && capAtEnd)
            {
                SetError(CapMessage);
            }
        }
        catch (Exception ex)
        {
            SetError("Microphone capture failed: " + ex.Message);
        }
        finally
        {
            if (audioStarted)
            {
                try { audioClient.Stop(); }
                catch { }
            }
            if (mixFormat != IntPtr.Zero) CoTaskMemFree(mixFormat);
            ReleaseCom(captureClient);
            ReleaseCom(audioClient);
            ReleaseCom(device);
            ReleaseCom(enumerator);
            if (comInitialized)
            {
                try { CoUninitialize(); }
                catch { }
            }
        }
    }

    /// <summary>
    /// Drains every packet the engine currently has buffered, converting it to
    /// PCM16 16 kHz and appending it to the session buffer. Returns false when
    /// the device reports an error (already recorded in Error); sets capReached
    /// when the 5-minute sample cap is hit.
    /// </summary>
    private bool DrainPackets(IAudioCaptureClient captureClient, Pcm16kResampler resampler,
        Session session, ref byte[] packetBuffer, ref int capturedSamples, out bool capReached)
    {
        capReached = false;
        while (true)
        {
            uint nextSize;
            int hr = captureClient.GetNextPacketSize(out nextSize);
            if (hr < 0)
            {
                SetError("Microphone capture failed (" + Hex(hr) + ").");
                return false;
            }
            if (nextSize == 0) return true;

            IntPtr data;
            uint frames;
            uint flags;
            ulong devicePosition;
            ulong qpcPosition;
            hr = captureClient.GetBuffer(out data, out frames, out flags,
                out devicePosition, out qpcPosition);
            if (hr < 0)
            {
                SetError("Microphone capture failed (" + Hex(hr) + ").");
                return false;
            }

            try
            {
                if (frames == 0) continue;
                if (frames > int.MaxValue)
                {
                    SetError("Microphone capture failed: audio packet is too large.");
                    return false;
                }

                int frameCount = (int)frames;
                byte[] converted;
                if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0)
                {
                    if ((flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0) resampler.Reset();
                    converted = resampler.ProcessSilence(frameCount);
                }
                else
                {
                    if (data == IntPtr.Zero)
                    {
                        SetError("Microphone capture failed: the device returned no audio buffer.");
                        return false;
                    }
                    long neededLong = (long)frameCount * resampler.BlockAlign;
                    if (neededLong > int.MaxValue)
                    {
                        SetError("Microphone capture failed: audio packet is too large.");
                        return false;
                    }
                    int needed = (int)neededLong;
                    if (packetBuffer.Length < needed) packetBuffer = new byte[needed];
                    Marshal.Copy(data, packetBuffer, 0, needed);
                    if ((flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0) resampler.Reset();
                    converted = resampler.Process(packetBuffer, 0, frameCount);
                }

                int produced = converted.Length / 2;
                int remaining = MaxOutputSamples - capturedSamples;
                if (produced >= remaining)
                {
                    if (remaining > 0) AppendPcm(session, converted, remaining * 2);
                    capturedSamples = MaxOutputSamples;
                    capReached = true;
                    return true;
                }
                if (produced > 0)
                {
                    AppendPcm(session, converted, converted.Length);
                    capturedSamples += produced;
                }
            }
            finally
            {
                captureClient.ReleaseBuffer(frames);
            }
        }
    }

    private static void AppendPcm(Session session, byte[] data, int count)
    {
        lock (session.BufferLock)
        {
            session.Pcm.Write(data, 0, count);
        }
    }

    // ---- Stop / error helpers -----------------------------------------------

    private void StopSession(Session session)
    {
        try { session.StopSignal.Set(); }
        catch (ObjectDisposedException) { }

        bool exited = false;
        try { exited = session.Worker.Join(StopJoinTimeoutMs); }
        catch (ThreadStateException) { exited = true; }

        if (exited)
        {
            try { session.StopSignal.Dispose(); }
            catch { }
        }
        else
        {
            // The worker still owns its COM objects and will release them as
            // soon as the pending device call returns; do not dispose the event
            // it may still touch. The session is abandoned, not awaited.
            SetError("Microphone capture did not stop within " + (StopJoinTimeoutMs / 1000) + " seconds.");
        }
    }

    private void SetError(string message)
    {
        if (message == null) return;
        Interlocked.CompareExchange(ref _error, message, null);
    }

    private static string Hex(int hr)
    {
        return "0x" + hr.ToString("X8", CultureInfo.InvariantCulture);
    }

    private static void ReleaseCom(object value)
    {
        if (value == null) return;
        try
        {
            if (Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
        catch
        {
        }
    }

    // ---- WAV output ---------------------------------------------------------

    private static byte[] SnapshotWav(Session session)
    {
        if (session == null) return BuildWav(new byte[0]);
        byte[] pcm;
        lock (session.BufferLock)
        {
            pcm = session.Pcm.ToArray();
        }
        return BuildWav(pcm);
    }

    /// <summary>
    /// Wraps raw mono PCM16 16 kHz sample bytes in a canonical 44-byte RIFF/WAVE
    /// header. An odd trailing byte is dropped; null or empty input yields a
    /// valid header-only WAV.
    /// </summary>
    internal static byte[] BuildWav(byte[] pcm16Mono16k)
    {
        if (pcm16Mono16k == null) throw new ArgumentNullException("pcm16Mono16k");
        int dataLength = pcm16Mono16k.Length - (pcm16Mono16k.Length & 1);
        byte[] wav = new byte[44 + dataLength];
        using (MemoryStream stream = new MemoryStream(wav, true))
        using (BinaryWriter writer = new BinaryWriter(stream, Encoding.ASCII))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataLength);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)WAVE_FORMAT_PCM);
            writer.Write((short)OutputChannels);
            writer.Write(OutputSampleRate);
            writer.Write(OutputByteRate);
            writer.Write((short)OutputBlockAlign);
            writer.Write((short)OutputBitsPerSample);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataLength);
            writer.Write(pcm16Mono16k, 0, dataLength);
        }
        return wav;
    }

    // ---- Mix format parsing -------------------------------------------------

    /// <summary>
    /// Reads a native WAVEFORMATEX (or WAVEFORMATEXTENSIBLE) returned by
    /// IAudioClient.GetMixFormat. Internal so the conversion path can be tested
    /// with synthetic headers.
    /// </summary>
    internal static bool TryReadMixFormat(IntPtr pFormat, out int sampleRate, out int channels,
        out int bitsPerSample, out bool isFloat)
    {
        sampleRate = 0;
        channels = 0;
        bitsPerSample = 0;
        isFloat = false;
        if (pFormat == IntPtr.Zero) return false;

        WAVEFORMATEX wf = (WAVEFORMATEX)Marshal.PtrToStructure(pFormat, typeof(WAVEFORMATEX));
        int tag = wf.wFormatTag;
        if (tag == WAVE_FORMAT_PCM)
        {
            isFloat = false;
        }
        else if (tag == WAVE_FORMAT_IEEE_FLOAT)
        {
            isFloat = true;
        }
        else if (tag == WAVE_FORMAT_EXTENSIBLE)
        {
            if (wf.cbSize < 22) return false;
            Guid subFormat = (Guid)Marshal.PtrToStructure(
                IntPtr.Add(pFormat, ExtensibleSubFormatOffset), typeof(Guid));
            if (subFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT) isFloat = true;
            else if (subFormat == KSDATAFORMAT_SUBTYPE_PCM) isFloat = false;
            else return false;
        }
        else
        {
            return false;
        }

        if (wf.nChannels < 1 || wf.nChannels > 64) return false;
        if (wf.nSamplesPerSec < 1 || wf.nSamplesPerSec > 384000) return false;
        if (wf.wBitsPerSample == 0) return false;

        channels = wf.nChannels;
        sampleRate = (int)wf.nSamplesPerSec;
        bitsPerSample = wf.wBitsPerSample;
        return true;
    }

    // ---- Format conversion (shared mode mix format -> mono PCM16 16 kHz) ----

    /// <summary>
    /// Streaming converter from an interleaved WASAPI mix format (PCM 8/16/24/32
    /// or IEEE float 32/64, any channel count) to mono PCM16 at 16 kHz.
    /// Channels are averaged; rate conversion is linear interpolation with the
    /// interpolation phase carried across blocks (and optionally reset on a
    /// device discontinuity). Kept free of COM so it can be exercised with
    /// synthetic input.
    /// </summary>
    internal sealed class Pcm16kResampler
    {
        private const int OutputRate = 16000;

        private enum SampleKind
        {
            Pcm8,
            Pcm16,
            Pcm24,
            Pcm32,
            Float32,
            Float64
        }

        private readonly int _channels;
        private readonly int _bytesPerSample;
        private readonly SampleKind _kind;
        private readonly double _step;

        // Absolute input-frame position of the next block's first frame, and of
        // the next output frame. Positions are measured in input frames.
        private long _framesConsumed;
        private double _nextOutputPos;
        private double _lastMono;
        private bool _hasLast;

        internal Pcm16kResampler(int sampleRate, int channels, int bitsPerSample, bool isFloat)
        {
            if (sampleRate <= 0 || sampleRate > 384000)
                throw new ArgumentOutOfRangeException("sampleRate");
            if (channels <= 0 || channels > 64)
                throw new ArgumentOutOfRangeException("channels");

            SampleKind kind;
            if (isFloat)
            {
                if (bitsPerSample == 32) kind = SampleKind.Float32;
                else if (bitsPerSample == 64) kind = SampleKind.Float64;
                else throw new NotSupportedException("Unsupported float sample size: " + bitsPerSample + " bits.");
            }
            else
            {
                if (bitsPerSample == 8) kind = SampleKind.Pcm8;
                else if (bitsPerSample == 16) kind = SampleKind.Pcm16;
                else if (bitsPerSample == 24) kind = SampleKind.Pcm24;
                else if (bitsPerSample == 32) kind = SampleKind.Pcm32;
                else throw new NotSupportedException("Unsupported PCM sample size: " + bitsPerSample + " bits.");
            }

            _kind = kind;
            _channels = channels;
            _bytesPerSample = bitsPerSample / 8;
            _step = (double)sampleRate / OutputRate;
            Reset();
        }

        internal int BlockAlign
        {
            get { return _channels * _bytesPerSample; }
        }

        /// <summary>
        /// Forgets interpolation history so the next block is treated as a new
        /// continuous stream (used on device discontinuities).
        /// </summary>
        internal void Reset()
        {
            _framesConsumed = 0;
            _nextOutputPos = 0.0;
            _lastMono = 0.0;
            _hasLast = false;
        }

        /// <summary>
        /// Converts frameCount interleaved frames from data[offset..] and
        /// returns the resulting PCM16 16 kHz mono bytes (little-endian).
        /// </summary>
        internal byte[] Process(byte[] data, int offset, int frameCount)
        {
            return ProcessCore(data, offset, frameCount, false);
        }

        /// <summary>
        /// Same as Process for a block the device flagged as silent, without
        /// reading a data pointer.
        /// </summary>
        internal byte[] ProcessSilence(int frameCount)
        {
            return ProcessCore(null, 0, frameCount, true);
        }

        private byte[] ProcessCore(byte[] data, int offset, int frameCount, bool silence)
        {
            if (frameCount < 0) throw new ArgumentOutOfRangeException("frameCount");
            if (!silence)
            {
                if (data == null) throw new ArgumentNullException("data");
                if (offset < 0) throw new ArgumentOutOfRangeException("offset");
                long needed = (long)frameCount * BlockAlign;
                if (needed > int.MaxValue || offset > data.Length - (int)needed)
                    throw new ArgumentException("The input buffer is shorter than the frame count.", "data");
            }
            if (frameCount == 0) return new byte[0];

            // Downmix each frame to a single mono value in [-1, 1].
            double[] mono = new double[frameCount];
            if (!silence)
            {
                int pos = offset;
                for (int f = 0; f < frameCount; f++)
                {
                    double sum = 0.0;
                    for (int c = 0; c < _channels; c++)
                    {
                        sum += ReadSample(data, pos);
                        pos += _bytesPerSample;
                    }
                    mono[f] = sum / _channels;
                }
            }

            int maxOut = (int)Math.Ceiling(frameCount / _step) + 2;
            byte[] output = new byte[maxOut * 2];
            int written = 0;
            long baseIndex = _framesConsumed;

            while (true)
            {
                double t = _nextOutputPos - baseIndex; // position relative to this block
                double value;
                if (t < -1.0 - 1e-9)
                {
                    break; // defensive: cannot happen for a well-formed stream
                }
                else if (t < 0.0)
                {
                    // Between the previous block's last frame (-1) and this block's first (0).
                    if (!_hasLast) break;
                    double frac = t + 1.0;
                    if (frac < 0.0) frac = 0.0;
                    else if (frac > 1.0) frac = 1.0;
                    value = _lastMono + (mono[0] - _lastMono) * frac;
                }
                else
                {
                    int i = (int)t;
                    if (i < frameCount - 1)
                    {
                        double frac = t - i;
                        value = mono[i] + (mono[i + 1] - mono[i]) * frac;
                    }
                    else if (i == frameCount - 1 && t - i <= 1e-9)
                    {
                        value = mono[i];
                    }
                    else
                    {
                        break; // needs the next block's first frame
                    }
                }

                short sample = ToPcm16(value);
                output[written] = (byte)(sample & 0xFF);
                output[written + 1] = (byte)((sample >> 8) & 0xFF);
                written += 2;
                _nextOutputPos += _step;
            }

            _framesConsumed += frameCount;
            _lastMono = mono[frameCount - 1];
            _hasLast = true;

            if (written == output.Length) return output;
            byte[] exact = new byte[written];
            Buffer.BlockCopy(output, 0, exact, 0, written);
            return exact;
        }

        private double ReadSample(byte[] data, int pos)
        {
            switch (_kind)
            {
                case SampleKind.Pcm8:
                    return (data[pos] - 128) / 128.0;

                case SampleKind.Pcm16:
                    return (short)(data[pos] | (data[pos + 1] << 8)) / 32768.0;

                case SampleKind.Pcm24:
                    {
                        int v = data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16);
                        if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                        return v / 8388608.0;
                    }

                case SampleKind.Pcm32:
                    {
                        int v = data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16) | (data[pos + 3] << 24);
                        return v / 2147483648.0;
                    }

                case SampleKind.Float32:
                    {
                        float f = BitConverter.ToSingle(data, pos);
                        if (float.IsNaN(f) || float.IsInfinity(f)) return 0.0;
                        return f;
                    }

                default:
                    {
                        double d = BitConverter.ToDouble(data, pos);
                        if (double.IsNaN(d) || double.IsInfinity(d)) return 0.0;
                        return d;
                    }
            }
        }

        private static short ToPcm16(double value)
        {
            if (double.IsNaN(value)) return 0;
            if (value > 1.0) value = 1.0;
            else if (value < -1.0) value = -1.0;
            int scaled = (int)Math.Round(value * 32767.0);
            if (scaled > 32767) scaled = 32767;
            else if (scaled < -32768) scaled = -32768;
            return (short)scaled;
        }
    }
}
