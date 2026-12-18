using HidSharp;
namespace Amr3DBridge.Core;

/// <summary>يدوّر على كل الدراعات المدعومة (DualShock 4 + دراع Amr3D stick) ويفتحها.</summary>
public static class PadFinder
{
    public static IEnumerable<HidDevice> Find() =>
        DeviceList.Local.GetHidDevices().Where(d => Ds4Device.IsDs4(d) || PhonePad.IsPhonePad(d));

    public static IPad? Open(HidDevice d) => Ds4Device.IsDs4(d) ? Ds4Device.Open(d) : PhonePad.Open(d);
}
