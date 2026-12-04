using System.Net.WebSockets;
using System.Runtime.InteropServices;

namespace BedMirror;

/// <summary>
/// Captures Windows Default Communications render endpoint (e.g. JBL Quantum610 Wireless Chat)
/// via WASAPI loopback whenever it differs from the Default Console/Multimedia endpoint,
/// converting frames to 48 kHz stereo 16-bit PCM and streaming over an mTLS WebSocket.
/// </summary>
public static class ChatAudioCapture
{
    private const uint AUDCLNT_SHAREMODE_SHARED = 0;
    private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
    private const ushort WAVE_FORMAT_PCM = 1;
    private const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
    private const ushort WAVE_FORMAT_EXTENSIBLE = 0xFFFE;
    private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00aa00389b71");

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid id, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(uint mode, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(uint shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint numBufferFrames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
        [PreserveSig] int IsFormatSupported(uint shareMode, IntPtr pFormat, out IntPtr pClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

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

    public static async Task StreamToWebSocketAsync(WebSocket ws, CancellationToken ct)
    {
        // Keep connection open and re-check every 1.5s if headset endpoints change dynamically.
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            if (!AudioControl.HasSeparateCommunicationsEndpoint())
            {
                await Task.Delay(1500, ct);
                continue;
            }

            try
            {
                await CaptureSessionAsync(ws, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Diagnostics.Log("ChatAudioCapture session ended: " + ex.Message);
                if (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    await Task.Delay(1000, ct);
                }
            }
        }
    }

    private static async Task CaptureSessionAsync(WebSocket ws, CancellationToken ct)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        IMMDevice? commDevice = null;
        IAudioClient? audioClient = null;
        IAudioCaptureClient? captureClient = null;
        IntPtr mixFormatPtr = IntPtr.Zero;

        try
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0, 2, out commDevice));
            Marshal.ThrowExceptionForHR(commDevice.GetId(out var commId));

            var audioClientIid = typeof(IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(commDevice.Activate(ref audioClientIid, 23, IntPtr.Zero, out var clientObj));
            audioClient = (IAudioClient)clientObj;

            Marshal.ThrowExceptionForHR(audioClient.GetMixFormat(out mixFormatPtr));
            var fmt = Marshal.PtrToStructure<WAVEFORMATEX>(mixFormatPtr);

            bool isFloat = fmt.wFormatTag == WAVE_FORMAT_IEEE_FLOAT;
            if (fmt.wFormatTag == WAVE_FORMAT_EXTENSIBLE && fmt.cbSize >= 22)
            {
                // SubFormat GUID starts at offset 24 inside WAVEFORMATEXTENSIBLE
                var subFormatBytes = new byte[16];
                Marshal.Copy(IntPtr.Add(mixFormatPtr, 24), subFormatBytes, 0, 16);
                isFloat = new Guid(subFormatBytes) == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
            }

            int srcRate = (int)fmt.nSamplesPerSec;
            int srcChannels = Math.Max(1, (int)fmt.nChannels);
            int srcBits = fmt.wBitsPerSample;

            // 100ms loopback buffer
            long bufferDuration = 1000000;
            Marshal.ThrowExceptionForHR(audioClient.Initialize(
                AUDCLNT_SHAREMODE_SHARED,
                AUDCLNT_STREAMFLAGS_LOOPBACK,
                bufferDuration,
                0,
                mixFormatPtr,
                IntPtr.Zero));

            var captureIid = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(audioClient.GetService(ref captureIid, out var capObj));
            captureClient = (IAudioCaptureClient)capObj;

            Marshal.ThrowExceptionForHR(audioClient.Start());
            Diagnostics.Log($"ChatAudioCapture started ({srcRate}Hz, {srcChannels}ch, {(isFloat ? "F32" : "PCM" + srcBits)})");

            long nextDeviceCheck = Environment.TickCount64 + 3000;
            var outList = new List<byte>(8192);

            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                if (Environment.TickCount64 >= nextDeviceCheck)
                {
                    nextDeviceCheck = Environment.TickCount64 + 3000;
                    if (!AudioControl.HasSeparateCommunicationsEndpoint()) break;
                    if (enumerator.GetDefaultAudioEndpoint(0, 2, out var currentComm) == 0)
                    {
                        try
                        {
                            if (currentComm.GetId(out var curId) == 0 && curId != commId) break;
                        }
                        finally { Marshal.ReleaseComObject(currentComm); }
                    }
                }

                Marshal.ThrowExceptionForHR(captureClient.GetNextPacketSize(out var packetFrames));
                if (packetFrames == 0)
                {
                    await Task.Delay(10, ct);
                    continue;
                }

                outList.Clear();
                while (packetFrames > 0)
                {
                    Marshal.ThrowExceptionForHR(captureClient.GetBuffer(out var dataPtr, out var numFrames, out var flags, out _, out _));
                    try
                    {
                        if (numFrames > 0 && (flags & AUDCLNT_BUFFERFLAGS_SILENT) == 0)
                        {
                            AppendConvertedStereo48kPcm16(dataPtr, (int)numFrames, srcRate, srcChannels, srcBits, isFloat, outList);
                        }
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(numFrames);
                    }
                    Marshal.ThrowExceptionForHR(captureClient.GetNextPacketSize(out packetFrames));
                }

                if (outList.Count > 0 && ws.State == WebSocketState.Open)
                {
                    var payload = outList.ToArray();
                    await ws.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Binary, true, ct);
                }
            }
        }
        finally
        {
            try { audioClient?.Stop(); } catch { }
            if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
            if (captureClient != null) Marshal.ReleaseComObject(captureClient);
            if (audioClient != null) Marshal.ReleaseComObject(audioClient);
            if (commDevice != null) Marshal.ReleaseComObject(commDevice);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static void AppendConvertedStereo48kPcm16(
        IntPtr dataPtr, int frames, int srcRate, int srcChannels, int srcBits, bool isFloat, List<byte> dest)
    {
        int bytesPerSample = Math.Max(1, srcBits / 8);
        int totalBytes = frames * srcChannels * bytesPerSample;
        var raw = new byte[totalBytes];
        Marshal.Copy(dataPtr, raw, 0, totalBytes);

        // Extract stereo float pairs [-1, 1]
        var left = new float[frames];
        var right = new float[frames];
        bool hasSignal = false;

        for (int f = 0; f < frames; f++)
        {
            int frameOffset = f * srcChannels * bytesPerSample;
            float l = ReadSample(raw, frameOffset, srcBits, isFloat);
            float r = srcChannels > 1
                ? ReadSample(raw, frameOffset + bytesPerSample, srcBits, isFloat)
                : l;
            if (Math.Abs(l) > 0.0002f || Math.Abs(r) > 0.0002f) hasSignal = true;
            left[f] = l;
            right[f] = r;
        }

        if (!hasSignal) return;

        int outFrames = srcRate == 48000 ? frames : Math.Max(1, (int)Math.Round(frames * 48000.0 / srcRate));
        double step = outFrames == frames ? 1.0 : (double)(frames - 1) / Math.Max(1, outFrames - 1);

        for (int i = 0; i < outFrames; i++)
        {
            float l, r;
            if (outFrames == frames)
            {
                l = left[i];
                r = right[i];
            }
            else
            {
                double pos = i * step;
                int idx = (int)pos;
                float frac = (float)(pos - idx);
                int next = Math.Min(frames - 1, idx + 1);
                l = left[idx] + (left[next] - left[idx]) * frac;
                r = right[idx] + (right[next] - right[idx]) * frac;
            }

            short sl = (short)Math.Clamp((int)(l * 32767f), -32768, 32767);
            short sr = (short)Math.Clamp((int)(r * 32767f), -32768, 32767);
            dest.Add((byte)(sl & 0xFF));
            dest.Add((byte)((sl >> 8) & 0xFF));
            dest.Add((byte)(sr & 0xFF));
            dest.Add((byte)((sr >> 8) & 0xFF));
        }
    }

    private static float ReadSample(byte[] raw, int offset, int bits, bool isFloat)
    {
        if (isFloat && bits == 32)
        {
            return BitConverter.ToSingle(raw, offset);
        }
        if (bits == 16)
        {
            return BitConverter.ToInt16(raw, offset) / 32768f;
        }
        if (bits == 32)
        {
            return BitConverter.ToInt32(raw, offset) / 2147483648f;
        }
        return 0f;
    }
}
