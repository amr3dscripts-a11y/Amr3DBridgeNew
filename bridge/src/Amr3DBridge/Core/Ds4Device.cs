using HidSharp;
namespace Amr3DBridge.Core;

public readonly record struct Rgb(byte R, byte G, byte B);
public readonly record struct Ds4State(byte LX, byte LY, byte RX, byte RY, byte B5, byte B6, byte B7, byte L2, byte R2);

/// <summary>قراءة دراع DualShock 4 (USB / Bluetooth) والتحكم في الإضاءة والاهتزاز.</summary>
public sealed class Ds4Device : IPad
{
    public string Path { get; }
    public bool IsBluetooth { get; }
    public string Kind => IsBluetooth ? "Bluetooth" : "USB";
    public bool Passthrough => false;
    public int Battery { get; private set; }
    public bool Charging { get; private set; }
    public bool IsAlive => _run;
    public event Action<IPad, Ds4State>? StateChanged;
    public event Action<IPad>? Disconnected;

    readonly HidStream _s;
    readonly int _outLen;
    readonly object _lock = new();
    Rgb _color; byte _small, _large;
    volatile bool _run = true;

    public static bool IsDs4(HidDevice d) => d.VendorID == 0x054C && (d.ProductID is 0x05C4 or 0x09CC);

    public static IEnumerable<HidDevice> Find() =>
        DeviceList.Local.GetHidDevices(0x054C).Where(IsDs4);

    Ds4Device(HidDevice d, HidStream s) { _s = s; Path = d.DevicePath; IsBluetooth = d.GetMaxInputReportLength() > 64; _outLen = IsBluetooth ? 78 : 32; }

    public static Ds4Device? Open(HidDevice d)
    {
        if (!d.TryOpen(out HidStream s)) return null;
        s.ReadTimeout = Timeout.Infinite;
        var dev = new Ds4Device(d, s);
        if (dev.IsBluetooth) { try { var f = new byte[37]; f[0] = 0x02; s.GetFeature(f); } catch { } } // تفعيل التقرير الكامل
        new Thread(dev.ReadLoop) { IsBackground = true }.Start();
        return dev;
    }

    void ReadLoop()
    {
        var buf = new byte[_s.Device.GetMaxInputReportLength()];
        while (_run)
        {
            try { _s.Read(buf); } catch { break; }
            int o = buf[0] == 0x11 ? 3 : (!IsBluetooth && buf[0] == 0x01 ? 1 : -1);
            if (o < 0) continue;
            int bat = buf[o + 29] & 0x0F; Charging = (buf[o + 29] & 0x10) != 0;
            Battery = Charging ? Math.Min(bat, 10) * 100 / 11 : Math.Min(bat + 1, 10) * 10;
            StateChanged?.Invoke(this, new Ds4State(buf[o], buf[o + 1], buf[o + 2], buf[o + 3], buf[o + 4], buf[o + 5], buf[o + 6], buf[o + 7], buf[o + 8]));
        }
        _run = false; Disconnected?.Invoke(this);
    }

    public void SetLight(Rgb c) { _color = c; Send(); }
    public void SetRumble(byte small, byte large) { _small = small; _large = large; Send(); }

    void Send()
    {
        lock (_lock)
        {
            var b = new byte[_outLen];
            if (!IsBluetooth)
            {
                b[0] = 0x05; b[1] = 0xFF; b[4] = _small; b[5] = _large; b[6] = _color.R; b[7] = _color.G; b[8] = _color.B;
            }
            else
            {
                b[0] = 0x11; b[1] = 0xC4; b[3] = 0x07; b[6] = _small; b[7] = _large; b[8] = _color.R; b[9] = _color.G; b[10] = _color.B;
                uint crc = Crc32(b, 74); b[74] = (byte)crc; b[75] = (byte)(crc >> 8); b[76] = (byte)(crc >> 16); b[77] = (byte)(crc >> 24);
            }
            try { _s.Write(b); } catch { }
        }
    }

    static uint Crc32(byte[] data, int len)
    {
        uint c = 0xFFFFFFFF;
        void Feed(byte x) { c ^= x; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1; }
        Feed(0xA2); for (int i = 0; i < len; i++) Feed(data[i]);
        return ~c;
    }

    public void Dispose() { _run = false; try { _s.Dispose(); } catch { } }
}
