using System.Net;
namespace Amr3DBridge.Core;

/// <summary>دراع Amr3D stick المتصل عبر الواي فاي (UDP). يُنشئه <see cref="WifiServer"/> عند وصول أول حزمة من الموبايل.</summary>
public sealed class WifiPad : IPad
{
    readonly WifiServer _srv;
    volatile bool _alive = true;
    Rgb _color;

    public string Path { get; }
    public string Kind => Passthrough ? "Amr3D stick (Wi-Fi) - وضع عادي" : "Amr3D stick (Wi-Fi) ← Xbox 360";
    public int Battery => -1;
    public bool Charging => false;
    public bool Passthrough { get; internal set; }
    public bool Alive => _alive;
    public event Action<IPad, Ds4State>? StateChanged;
    public event Action<IPad>? Disconnected;

    internal IPEndPoint Remote { get; set; }
    internal long LastSeen { get; set; }
    internal long LastAttachTry { get; set; }
    internal int LastSeq { get; set; } = -1;
    internal bool Attached { get; set; }
    internal bool HasColor { get; private set; }
    internal Rgb Color => _color;

    internal WifiPad(WifiServer srv, string id, IPEndPoint remote)
    {
        _srv = srv; Path = "wifi:" + id; Remote = remote; LastSeen = Environment.TickCount64;
    }

    internal void Feed(Ds4State s) => StateChanged?.Invoke(this, s);
    internal void RaiseGone() => Disconnected?.Invoke(this);

    public void SetLight(Rgb c) { _color = c; HasColor = true; _srv.SendLight(this); }
    public void SetRumble(byte small, byte large) { }
    public void Dispose() { _alive = false; }
}
