using System.Net;
using System.Net.Sockets;
using System.Text;
namespace Amr3DBridge.Core;

/// <summary>
/// يستقبل دراعات Amr3D stick عبر الواي فاي (UDP، المنفذ 26760). كل الحزم تبدأ بـ "A3D" ثم نوع الحزمة:
///   1 (موبايل ← جسر): 4 بايت معرّف الموبايل + 9 بايت تقرير (نفس تقرير البلوتوث بدون ID).
///   2 (جسر ← موبايل): RGB لون اللاعب، ويُعاد إرساله كل نصف ثانية فهو أيضًا إشارة "متصل".
///   3 (موبايل ← بث): بحث عن الجسر في الشبكة.   4 (جسر ← موبايل): رد البحث + اسم الكمبيوتر.
///   5 (موبايل ← جسر): مايك: 4 بايت معرّف + 2 بايت تسلسل + 480 عينة PCM16 (10ms، 48kHz أحادي).   6 (جسر ← موبايل): ack + اسم الكمبيوتر.
/// الموبايل اللي ما بعتش حزم لمدة ثانيتين يُعتبر فصل.
/// </summary>
public sealed class WifiServer : IDisposable
{
    public const int Port = 26760;
    const int ReportLen = 17; // 3 magic + 1 type + 4 id + 9 report

    readonly UdpClient _udp;
    /// <summary>يربط دراع واي فاي جديد بخانة (يضبطه BridgeManager لو ViGEmBus شغال).</summary>
    public Func<WifiPad, bool>? Attach { get; set; }
    /// <summary>صوت المايك الوارد: (الحزمة، بداية العينات، عدد البايتات).</summary>
    public event Action<byte[], int, int>? Audio;
    long _lastAck;
    readonly Dictionary<string, WifiPad> _pads = new();
    readonly object _lock = new();
    readonly Timer _tick;
    volatile bool _run = true;

    public WifiServer()
    {
        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, Port)) { EnableBroadcast = true };
        // ويندوز يرمي استثناء في Receive لو موبايل اختفى؛ نمنع ده (SIO_UDP_CONNRESET)
        try { _udp.Client.IOControl((IOControlCode)(-1744830452), new byte[] { 0 }, null); } catch { }
        new Thread(RxLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        _tick = new Timer(_ => Tick(), null, 500, 500);
    }

    /// <summary>صحيح لو فيه موبايل بيبعت دراع دلوقتي.</summary>
    public bool HasPad { get { lock (_lock) return _pads.Count > 0; } }

    public static string[] LocalAddresses() =>
        Dns.GetHostAddresses(Dns.GetHostName())
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            .Select(a => a.ToString()).Distinct().ToArray();

    void RxLoop()
    {
        var ep = new IPEndPoint(IPAddress.Any, 0);
        while (_run)
        {
            byte[] b;
            try { b = _udp.Receive(ref ep); }
            catch (SocketException) { if (!_run) break; continue; }
            catch { break; }
            if (b.Length < 4 || b[0] != (byte)'A' || b[1] != (byte)'3' || b[2] != (byte)'D') continue;
            try { Handle(b, new IPEndPoint(ep.Address, ep.Port)); } catch { }
        }
    }

    void Handle(byte[] b, IPEndPoint from)
    {
        if (b[3] == 3) // بحث: نرد باسم الكمبيوتر
        {
            var name = Encoding.UTF8.GetBytes(Environment.MachineName);
            var reply = new byte[4 + name.Length];
            reply[0] = (byte)'A'; reply[1] = (byte)'3'; reply[2] = (byte)'D'; reply[3] = 4;
            Buffer.BlockCopy(name, 0, reply, 4, name.Length);
            _udp.Send(reply, reply.Length, from);
            return;
        }
        if (b[3] == 5) // صوت المايك: 3 magic + type + 4 id + 2 seq + PCM
        {
            if (b.Length <= 10) return;
            Audio?.Invoke(b, 10, b.Length - 10);
            long t = Environment.TickCount64;
            if (t - _lastAck >= 500) // نرد "ack" كل نصف ثانية: ده اللي بيخلي الموبايل يعرف إنه متصل
            {
                _lastAck = t;
                var nm = Encoding.UTF8.GetBytes(Environment.MachineName);
                var ack = new byte[4 + nm.Length];
                ack[0] = (byte)'A'; ack[1] = (byte)'3'; ack[2] = (byte)'D'; ack[3] = 6;
                Buffer.BlockCopy(nm, 0, ack, 4, nm.Length);
                _udp.Send(ack, ack.Length, from);
            }
            return;
        }
        if (b[3] != 1 || b.Length < ReportLen) return;

        string id = Convert.ToHexString(b, 4, 4);
        WifiPad pad;
        lock (_lock)
        {
            if (!_pads.TryGetValue(id, out pad!) || !pad.Alive)
                _pads[id] = pad = new WifiPad(this, id, from);
        }
        long prevSeen = pad.LastSeen;
        pad.Remote = from; pad.LastSeen = Environment.TickCount64;
        if (pad.LastSeen - prevSeen > 1500) pad.LastSeq = -1; // جلسة جديدة (الترقيم بيبدأ من رقم عشوائي)
        bool fresh = true;
        if (b.Length >= ReportLen + 2) // رقم التسلسل: بنتجاهل المكرر والأقدم عشان ما يرجّعش زر لورا
        {
            int sq = b[17] | (b[18] << 8);
            if (pad.LastSeq >= 0 && (short)(sq - pad.LastSeq) <= 0) fresh = false; else pad.LastSeq = sq;
        }

        var r = new byte[10]; r[0] = 1; Buffer.BlockCopy(b, 8, r, 1, 9);
        pad.Passthrough = (r[3] & 0x10) != 0;

        if (!pad.Attached && Attach != null && pad.LastSeen - pad.LastAttachTry >= 1000)
        {
            pad.LastAttachTry = pad.LastSeen;
            pad.Attached = Attach(pad); // يفشل لو الـ 4 خانات مشغولة؛ نعيد المحاولة كل ثانية
        }
        if (pad.Attached && fresh) pad.Feed(PhonePad.ToDs4(r));
    }

    internal void SendLight(WifiPad p)
    {
        if (!p.HasColor) return;
        var c = p.Color;
        try { _udp.Send(new byte[] { (byte)'A', (byte)'3', (byte)'D', 2, c.R, c.G, c.B }, 7, p.Remote); } catch { }
    }

    void Tick()
    {
        long now = Environment.TickCount64;
        var gone = new List<WifiPad>();
        List<WifiPad> alive;
        lock (_lock)
        {
            foreach (var kv in _pads.ToList())
            {
                if (!kv.Value.Alive) _pads.Remove(kv.Key);
                else if (now - kv.Value.LastSeen > 2000) { _pads.Remove(kv.Key); gone.Add(kv.Value); }
            }
            alive = _pads.Values.ToList();
        }
        foreach (var p in gone) { if (p.Attached) p.RaiseGone(); else p.Dispose(); }
        foreach (var p in alive) if (p.Attached) SendLight(p); // UDP قد يضيّع حزمة: نعيد اللون دايمًا
    }

    public void Dispose()
    {
        _run = false; _tick.Dispose();
        try { _udp.Close(); } catch { }
    }
}
