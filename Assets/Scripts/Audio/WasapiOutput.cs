using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

// Windows' own audio output (WASAPI, shared mode), used to play the game's sound on a device
// other than Windows' default (AudioOutputRouter): Unity has no way to pick its output device.
// The device list (with Windows' names), and a player that takes float samples - interleaved, at
// the rate and channel count it was opened with - and plays them on that device from its own
// thread; Windows converts the rate and the channels to the device's (AUTOCONVERTPCM). Plain C#
// over COM, no Unity: it builds and runs outside the game too.
public static class WasapiOutput
{
    public struct Device
    {
        public string Id;
        public string Name;
    }

    // The active output devices, by name; and which is Windows' default ("" if none).
    public static List<Device> List(out string defaultId)
    {
        var list = new List<Device>();
        defaultId = "";
        IMMDeviceEnumerator enumerator = null;
        try
        {
            CoInitializeEx(IntPtr.Zero, CoinitMultithreaded);
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(RenderFlow, ConsoleRole, out IMMDevice standard) == 0 && standard != null)
            {
                standard.GetId(out defaultId);
                Marshal.ReleaseComObject(standard);
            }
            if (enumerator.EnumAudioEndpoints(RenderFlow, DeviceStateActive, out IMMDeviceCollection devices) != 0 || devices == null)
                return list;
            devices.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (devices.Item(i, out IMMDevice device) != 0 || device == null)
                    continue;
                device.GetId(out string id);
                list.Add(new Device { Id = id, Name = FriendlyName(device) ?? id });
                Marshal.ReleaseComObject(device);
            }
            Marshal.ReleaseComObject(devices);
        }
        catch (Exception)
        {
            // No WASAPI (not Windows, or COM unavailable): an empty list - the game's own output stays.
        }
        finally
        {
            if (enumerator != null)
                Marshal.ReleaseComObject(enumerator);
        }
        return list;
    }

    private static string FriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(StgmRead, out IPropertyStore store) != 0 || store == null)
            return null;
        try
        {
            PropertyKey key = FriendlyNameKey;
            if (store.GetValue(ref key, out PropVariant value) != 0)
                return null;
            string name = value.Type == VtLpwstr ? Marshal.PtrToStringUni(value.Pointer) : null;
            PropVariantClear(ref value);
            return name;
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    // A device playing what it's given. Write from any one thread (the game's audio thread);
    // the samples go out from the player's own. Failed: the device went (unplugged, taken
    // exclusively) - it's stopped, the caller goes back to the game's own output.
    public sealed class Player : IDisposable
    {
        private readonly string deviceId;
        private readonly int rate, channels;
        private readonly float[] ring;
        private int readAt, writeAt, held; // in samples (frames x channels)
        private readonly object gate = new object();
        private readonly Thread thread;
        private volatile bool running = true;
        public volatile bool Failed;
        public volatile string Error = "";
        public volatile bool Started;
        public long Played; // frames handed to the device (for tests)

        // Kept between this many and twice as many frames waiting, beyond which the oldest go
        // (the game's clock and the device's drift apart a little over time).
        private readonly int keepFrames;

        public Player(string deviceId, int rate, int channels)
        {
            this.deviceId = deviceId;
            this.rate = rate;
            this.channels = channels;
            ring = new float[rate * channels]; // a second
            keepFrames = rate * 60 / 1000;     // 60 ms
            thread = new Thread(Run) { IsBackground = true, Name = "WasapiOutput" };
            thread.Start();
        }

        public void Write(float[] data, int count)
        {
            lock (gate)
            {
                for (int i = 0; i < count; i++)
                {
                    ring[writeAt] = data[i];
                    writeAt = (writeAt + 1) % ring.Length;
                }
                held += count;
                if (held > ring.Length)
                {
                    readAt = (readAt + held - ring.Length) % ring.Length;
                    held = ring.Length;
                }
                // Too far behind: the oldest go, back to the usual delay.
                int most = keepFrames * 2 * channels;
                if (held > most)
                {
                    int drop = held - keepFrames * channels;
                    readAt = (readAt + drop) % ring.Length;
                    held -= drop;
                }
            }
        }

        // Copies up to 'frames' frames into the device's buffer; the rest silence.
        private int Read(IntPtr buffer, int frames)
        {
            int wanted = frames * channels;
            int got;
            lock (gate)
            {
                got = Math.Min(held, wanted);
                int first = Math.Min(got, ring.Length - readAt);
                Marshal.Copy(ring, readAt, buffer, first);
                if (got > first)
                    Marshal.Copy(ring, 0, buffer + first * 4, got - first);
                readAt = (readAt + got) % ring.Length;
                held -= got;
            }
            if (got < wanted)
                Marshal.Copy(new float[wanted - got], 0, buffer + got * 4, wanted - got);
            return got / channels;
        }

        private void Run()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient client = null;
            IAudioRenderClient render = null;
            IntPtr format = IntPtr.Zero;
            try
            {
                CoInitializeEx(IntPtr.Zero, CoinitMultithreaded);
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                Check(enumerator.GetDevice(deviceId, out device), "GetDevice");
                Guid clientId = typeof(IAudioClient).GUID;
                Check(device.Activate(ref clientId, ClsctxAll, IntPtr.Zero, out object activated), "Activate");
                client = (IAudioClient)activated;
                format = FloatFormat(rate, channels);
                Check(client.Initialize(SharedMode, AutoConvertPcm | SrcDefaultQuality, 1000000, 0, format, IntPtr.Zero), "Initialize");
                Check(client.GetBufferSize(out int bufferFrames), "GetBufferSize");
                Guid renderId = typeof(IAudioRenderClient).GUID;
                Check(client.GetService(ref renderId, out object service), "GetService");
                render = (IAudioRenderClient)service;
                // Start on a little silence, then keep the device about keepFrames ahead.
                if (render.GetBuffer(keepFrames, out IntPtr first) == 0)
                {
                    Marshal.Copy(new float[keepFrames * channels], 0, first, keepFrames * channels);
                    render.ReleaseBuffer(keepFrames, 0);
                }
                Check(client.Start(), "Start");
                Started = true;
                while (running)
                {
                    Check(client.GetCurrentPadding(out int padding), "GetCurrentPadding");
                    int want = Math.Min(bufferFrames - padding, keepFrames * 2 - padding);
                    int waiting;
                    lock (gate)
                        waiting = held / channels;
                    // What's there; silence only when the device is about to run dry.
                    int frames = padding < keepFrames / 4 ? want : Math.Min(want, waiting);
                    if (frames > 0)
                    {
                        Check(render.GetBuffer(frames, out IntPtr buffer), "GetBuffer");
                        Read(buffer, frames);
                        Check(render.ReleaseBuffer(frames, 0), "ReleaseBuffer");
                        Interlocked.Add(ref Played, frames);
                    }
                    Thread.Sleep(4);
                }
                client.Stop();
            }
            catch (Exception e)
            {
                Error = e.Message;
                Failed = true;
            }
            finally
            {
                if (format != IntPtr.Zero)
                    Marshal.FreeHGlobal(format);
                if (render != null)
                    Marshal.ReleaseComObject(render);
                if (client != null)
                    Marshal.ReleaseComObject(client);
                if (device != null)
                    Marshal.ReleaseComObject(device);
                if (enumerator != null)
                    Marshal.ReleaseComObject(enumerator);
            }
        }

        public void Dispose()
        {
            running = false;
            if (thread.IsAlive)
                thread.Join(500);
        }

        private static void Check(int hresult, string what)
        {
            if (hresult < 0)
                throw new Exception($"{what} 0x{hresult:X8}");
        }
    }

    // WAVEFORMATEXTENSIBLE: 32-bit float, 'channels' channels (front left/right first), at 'rate'.
    private static IntPtr FloatFormat(int rate, int channels)
    {
        IntPtr format = Marshal.AllocHGlobal(40);
        short blockAlign = (short)(channels * 4);
        Marshal.WriteInt16(format, 0, unchecked((short)0xFFFE)); // WAVE_FORMAT_EXTENSIBLE
        Marshal.WriteInt16(format, 2, (short)channels);
        Marshal.WriteInt32(format, 4, rate);
        Marshal.WriteInt32(format, 8, rate * blockAlign);
        Marshal.WriteInt16(format, 12, blockAlign);
        Marshal.WriteInt16(format, 14, 32);
        Marshal.WriteInt16(format, 16, 22);  // the extension's size
        Marshal.WriteInt16(format, 18, 32);  // valid bits
        Marshal.WriteInt32(format, 20, channels == 1 ? 0x4 : channels == 2 ? 0x3 : 0); // speaker mask
        byte[] floatGuid = new Guid("00000003-0000-0010-8000-00aa00389b71").ToByteArray(); // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT
        Marshal.Copy(floatGuid, 0, format + 24, 16);
        return format;
    }

    // --- COM ---
    private const int RenderFlow = 0, ConsoleRole = 0, DeviceStateActive = 1, StgmRead = 0, ClsctxAll = 23;
    private const int SharedMode = 0;
    private const int AutoConvertPcm = unchecked((int)0x80000000), SrcDefaultQuality = 0x08000000;
    private const int CoinitMultithreaded = 0;
    private const ushort VtLpwstr = 31;
    private static readonly PropertyKey FriendlyNameKey = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, int coInit);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format;
        public int Id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator
    {
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out int frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out int frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(int frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(int frames, int flags);
    }
}
