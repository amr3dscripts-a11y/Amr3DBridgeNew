using HidSharp;
namespace Amr3DBridge.Core;

/// <summary>
/// دراع Amr3D stick (تطبيق الأندرويد) كجهاز HID عبر البلوتوث.
/// تقرير الدخل: ID=1 ثم 9 بايت: [0..1] أزرار (16 بت)، [2] hat في النصف الأدنى + علم الوضع (0x10)،
/// [3] LX، [4] LY، [5] RX، [6] RY، [7] L2، [8] R2.
/// تقرير الخرج: ID=2 ثم 3 بايت RGB (لون اللاعب يظهر في شريط الدراع وإضاءة إشعارات الموبايل).
/// علم الوضع 0x10: 1 = دراع عادي (بدون تحويل)، 0 = تحويل إلى Xbox 360.
/// </summary>
public sealed class PhonePad : IPad
{
    const byte ReportId = 1;
    const byte LightReportId = 2;
    const int InLen = 10;   // ID + 9 بايت
    const int OutLen = 4;   // ID + RGB
    const uint GamePadUsage = 0x00010005; // Generic Desktop / Game Pad

    public string Path { get; }
    public string Kind => Passthrough ? "Amr3D stick - وضع عادي" : "Amr3D stick ← Xbox 360";
    public int Battery => -1;
    public bool Charging => false;
    /// <summary>صحيح لو الموبايل في وضع "دراع عادي": الجسر لا يحوّله إلى Xbox 360.</summary>
    public bool Passthrough => _pass;
    public event Action<IPad, Ds4State>? StateChanged;
    public event Action<IPad>? Disconnected;

    readonly HidStream _s;
    readonly bool _hasLight;
    readonly object _lock = new();
    volatile bool _run = true;
    volatile bool _pass;

    public static bool IsPhonePad(HidDevice d)
    {
        try
        {
            if (d.VendorID is 0x054C or 0x045E) return false; // Sony / Microsoft (دراع حقيقي أو افتراضي)
            if (d.GetMaxInputReportLength() != InLen) return false;
            string name = "";
            try { name = d.GetProductName(); } catch { }
            if (name.Contains("Amr3D", StringComparison.OrdinalIgnoreCase)) return true;
            // لو الاسم غير ظاهر: لازم يكون Game Pad بلا تقارير Feature، وخرجه إما 0 (نسخة قديمة) أو تقرير اللون (4)
            if (d.GetMaxFeatureReportLength() != 0) return false;
            int outLen = d.GetMaxOutputReportLength();
            if (outLen != 0 && outLen != OutLen) return false;
            return d.GetReportDescriptor().DeviceItems.Any(i => i.Usages.GetAllValues().Contains(GamePadUsage));
        }
        catch { return false; }
    }

    PhonePad(HidDevice d, HidStream s)
    {
        _s = s; Path = d.DevicePath;
        try { _hasLight = d.GetMaxOutputReportLength() == OutLen; } catch { }
    }

    public static PhonePad? Open(HidDevice d)
    {
        if (!d.TryOpen(out HidStream s)) return null;
        s.ReadTimeout = Timeout.Infinite;
        var dev = new PhonePad(d, s);
        new Thread(dev.ReadLoop) { IsBackground = true }.Start();
        return dev;
    }

    void ReadLoop()
    {
        var buf = new byte[_s.Device.GetMaxInputReportLength()];
        while (_run)
        {
            int n;
            try { n = _s.Read(buf); } catch { break; }
            if (n < InLen || buf[0] != ReportId) continue;
            _pass = (buf[3] & 0x10) != 0;
            StateChanged?.Invoke(this, ToDs4(buf));
        }
        _run = false; Disconnected?.Invoke(this);
    }

    /// <summary>تحويل تقرير الموبايل إلى تخطيط DualShock 4 الذي يفهمه بقية الجسر.</summary>
    internal static Ds4State ToDs4(byte[] b)
    {
        int bits = b[1] | (b[2] << 8);
        int hat = b[3] & 0x0F; if (hat > 8) hat = 8;
        int b5 = hat;
        if ((bits & (1 << 0)) != 0) b5 |= 0x10; // Square
        if ((bits & (1 << 1)) != 0) b5 |= 0x20; // Cross
        if ((bits & (1 << 2)) != 0) b5 |= 0x40; // Circle
        if ((bits & (1 << 3)) != 0) b5 |= 0x80; // Triangle
        int b6 = 0;
        if ((bits & (1 << 4)) != 0) b6 |= 0x01;  // L1
        if ((bits & (1 << 5)) != 0) b6 |= 0x02;  // R1
        if ((bits & (1 << 6)) != 0) b6 |= 0x04;  // L2 (رقمي)
        if ((bits & (1 << 7)) != 0) b6 |= 0x08;  // R2 (رقمي)
        if ((bits & (1 << 8)) != 0) b6 |= 0x10;  // Share
        if ((bits & (1 << 9)) != 0) b6 |= 0x20;  // Options
        if ((bits & (1 << 10)) != 0) b6 |= 0x40; // L3
        if ((bits & (1 << 11)) != 0) b6 |= 0x80; // R3
        int b7 = 0;
        if ((bits & (1 << 12)) != 0) b7 |= 0x01; // Home / PS
        if ((bits & (1 << 13)) != 0) b7 |= 0x02; // Touchpad
        return new Ds4State(b[4], b[5], b[6], b[7], (byte)b5, (byte)b6, (byte)b7, b[8], b[9]);
    }

    /// <summary>يرسل لون اللاعب للموبايل (شريط الدراع + وميض إشعارات الشاشة). يتجاهل النسخ القديمة من التطبيق.</summary>
    public void SetLight(Rgb c)
    {
        if (!_hasLight) return;
        lock (_lock) { try { _s.Write(new byte[] { LightReportId, c.R, c.G, c.B }); } catch { } }
    }

    public void SetRumble(byte small, byte large) { } // الموبايل بلا اهتزاز عبر البلوتوث

    public void Dispose() { _run = false; try { _s.Dispose(); } catch { } }
}
