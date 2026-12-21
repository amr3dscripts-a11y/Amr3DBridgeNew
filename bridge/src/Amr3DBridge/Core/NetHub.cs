namespace Amr3DBridge.Core;

/// <summary>
/// الخوادم الشبكية اللي بتستقبل من تطبيق الموبايل: UDP 26760 (دراع + مايك) وصفحة الويب TCP 26761.
/// مستقلة عن ViGEmBus، فالمايك يشتغل حتى لو ViGEmBus مش مثبّت.
/// </summary>
public sealed class NetHub : IDisposable
{
    public WifiServer? Wifi { get; }
    public WebPadServer? Web { get; }
    public MicEngine Mic { get; } = new();
    readonly string _wifiErr = "", _webErr = "";

    public NetHub()
    {
        try { Wifi = new WifiServer(); Wifi.Audio += Mic.OnAudio; } catch (Exception ex) { _wifiErr = ex.Message; }
        if (Wifi != null) { try { Web = new WebPadServer(Mic); } catch (Exception ex) { _webErr = ex.Message; } }
    }

    /// <summary>سطر بعناوين الجسر على الشبكة.</summary>
    public string Info => Wifi == null
        ? $"Wi-Fi: تعذر فتح المنفذ {WifiServer.Port} ({_wifiErr})"
        : "Wi-Fi: " + string.Join(" / ", WifiServer.LocalAddresses()) + ":" + WifiServer.Port
          + (Web == null ? (_webErr.Length > 0 ? $"   |   صفحة الأيفون: تعذر التشغيل ({_webErr})" : "")
                         : "   |   أيفون/متصفح: " + WebUrl);

    /// <summary>عنوان صفحة الأيفون/المتصفح (للـ QR).</summary>
    public string WebUrl => "http://" + (WifiServer.LocalAddresses().FirstOrDefault() ?? "IP") + ":" + WebPadServer.Port;

    public void Dispose() { Web?.Dispose(); Wifi?.Dispose(); Mic.Dispose(); }
}
