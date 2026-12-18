namespace Amr3DBridge.Core;

/// <summary>أي دراع حقيقي يقدر الجسر يقرأه: DualShock 4 أو دراع Amr3D stick (تطبيق الموبايل).</summary>
public interface IPad : IDisposable
{
    string Path { get; }
    /// <summary>نوع الاتصال للعرض (USB / Bluetooth / ...).</summary>
    string Kind { get; }
    /// <summary>نسبة البطارية، أو -1 لو غير معروفة.</summary>
    int Battery { get; }
    bool Charging { get; }
    /// <summary>صحيح لو الدراع في وضع "عادي": الجسر لا يحوّله إلى Xbox 360 (خاص بدراع الموبايل).</summary>
    bool Passthrough { get; }
    event Action<IPad, Ds4State>? StateChanged;
    event Action<IPad>? Disconnected;
    void SetLight(Rgb c);
    void SetRumble(byte small, byte large);
}
