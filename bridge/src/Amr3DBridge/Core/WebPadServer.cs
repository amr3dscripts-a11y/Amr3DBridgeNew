using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
namespace Amr3DBridge.Core;

/// <summary>
/// خادم ويب صغير (TCP، المنفذ 26761) يقدّم صفحة الدراع للأيفون وأي متصفح، ويستقبل الأزرار عبر WebSocket.
/// كل اتصال ويب يتحول إلى حزم UDP بنفس بروتوكول تطبيق الأندرويد ويُرسل لـ <see cref="WifiServer"/> على نفس الجهاز،
/// فيظهر كدراع عادي في الخانات بنفس اللون وزر الوضع. لون اللاعب يرجع للصفحة كرسالة "L,r,g,b".
/// </summary>
public sealed class WebPadServer : IDisposable
{
    public const int Port = 26761;
    public const int SecurePort = 26762;
    public string? SecureError { get; private set; }
    readonly WebApplication _app;
    readonly MicEngine _mic;
    readonly byte[] _pad, _micPage, _index;

    static byte[] Res(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException(name + " missing");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public WebPadServer(MicEngine mic)
    {
        _mic = mic;
        _pad = Res("pad.html"); _micPage = Res("mic.html"); _index = Res("index.html");
        X509Certificate2? cert = null;
        try { cert = LoadOrCreateCert(); } catch (Exception ex) { SecureError = ex.Message; }
        var b = WebApplication.CreateSlimBuilder();
        b.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Any, Port);
            if (cert != null) k.Listen(IPAddress.Any, SecurePort, o => o.UseHttps(cert));
        });
        b.Logging.ClearProviders();
        _app = b.Build();
        _app.UseWebSockets();
        _app.MapGet("/", () => Results.Bytes(_index, "text/html; charset=utf-8"));
        _app.MapGet("/pad", () => Results.Bytes(_pad, "text/html; charset=utf-8"));
        _app.MapGet("/mic", () => Results.Bytes(_micPage, "text/html; charset=utf-8"));
        _app.Map("/ws", Socket);
        _app.Map("/micws", MicSocket);
        _app.StartAsync().GetAwaiter().GetResult(); // يرمي استثناء لو المنفذ مشغول
    }

    /// <summary>شهادة HTTPS موقّعة ذاتيًا (Safari بيطلب HTTPS عشان يسمح بالمايك). بتتحفظ وبتتجدد لو عناوين الجهاز اتغيّرت.</summary>
    static X509Certificate2 LoadOrCreateCert()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Amr3DBridge");
        Directory.CreateDirectory(dir);
        var pfx = Path.Combine(dir, "web.pfx"); var ipsFile = Path.Combine(dir, "web.ips");
        var ips = WifiServer.LocalAddresses().OrderBy(x => x).ToList();
        var key = string.Join(",", ips);
        const string pw = "amr3d-local";
        if (File.Exists(pfx) && File.Exists(ipsFile) && File.ReadAllText(ipsFile) == key)
        {
            try { var c = new X509Certificate2(pfx, pw); if (c.NotAfter > DateTime.Now.AddDays(20)) return c; } catch { }
        }
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=Amr3D Bridge", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost"); san.AddDnsName(Environment.MachineName);
        san.AddIpAddress(IPAddress.Loopback);
        foreach (var ip in ips) if (IPAddress.TryParse(ip, out var a)) san.AddIpAddress(a);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        using var self = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(360));
        File.WriteAllBytes(pfx, self.Export(X509ContentType.Pfx, pw));
        File.WriteAllText(ipsFile, key);
        return new X509Certificate2(pfx, pw);
    }

    async Task MicSocket(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        using var cts = new CancellationTokenSource();
        var ack = Task.Run(async () =>
        {
            var msg = Encoding.UTF8.GetBytes("ok," + Environment.MachineName);
            try
            {
                while (!cts.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    await ws.SendAsync(msg, WebSocketMessageType.Text, true, cts.Token);
                    await Task.Delay(500, cts.Token);
                }
            }
            catch { }
        });
        var buf = new byte[4096];
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var res = await ws.ReceiveAsync(buf, CancellationToken.None);
                if (res.MessageType == WebSocketMessageType.Close) break;
                if (res.MessageType == WebSocketMessageType.Binary && res.EndOfMessage && res.Count == 960) _mic.OnAudio(buf, 0, res.Count);
            }
        }
        catch { }
        cts.Cancel();
        try { await ack; } catch { }
    }

    static async Task Socket(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        try { udp.Client.IOControl((IOControlCode)(-1744830452), new byte[] { 0 }, null); } catch { }
        var dest = new IPEndPoint(IPAddress.Loopback, WifiServer.Port);
        using var cts = new CancellationTokenSource();

        // الجسر ← الصفحة: لون اللاعب (حزمة نوع 2)
        var down = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var r = await udp.ReceiveAsync(cts.Token);
                    var d = r.Buffer;
                    if (d.Length >= 7 && d[0] == (byte)'A' && d[1] == (byte)'3' && d[2] == (byte)'D' && d[3] == 2 && ws.State == WebSocketState.Open)
                    {
                        var msg = Encoding.ASCII.GetBytes($"L,{d[4]},{d[5]},{d[6]}");
                        await ws.SendAsync(msg, WebSocketMessageType.Text, true, cts.Token);
                    }
                }
            }
            catch { }
        });

        // الصفحة ← الجسر: تقرير 9 بايت (نفس تقرير الموبايل بدون ID) داخل حزمة 17 بايت
        var pkt = new byte[17];
        pkt[0] = (byte)'A'; pkt[1] = (byte)'3'; pkt[2] = (byte)'D'; pkt[3] = 1;
        RandomNumberGenerator.GetBytes(4).CopyTo(pkt, 4);
        var buf = new byte[64];
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var res = await ws.ReceiveAsync(buf, CancellationToken.None);
                if (res.MessageType == WebSocketMessageType.Close) break;
                if (res.MessageType == WebSocketMessageType.Binary && res.Count == 9)
                {
                    Buffer.BlockCopy(buf, 0, pkt, 8, 9);
                    await udp.SendAsync(pkt, pkt.Length, dest);
                }
            }
        }
        catch { }
        cts.Cancel();
        try { await down; } catch { }
    }

    public void Dispose()
    {
        try { _app.StopAsync().Wait(1500); } catch { }
    }
}
