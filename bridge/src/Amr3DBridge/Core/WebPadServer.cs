using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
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
    readonly WebApplication _app;
    readonly byte[] _html;

    public WebPadServer()
    {
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("pad.html")
                       ?? throw new InvalidOperationException("pad.html missing"))
        using (var ms = new MemoryStream())
        {
            s.CopyTo(ms);
            _html = ms.ToArray();
        }
        var b = WebApplication.CreateSlimBuilder();
        b.WebHost.UseUrls($"http://0.0.0.0:{Port}");
        b.Logging.ClearProviders();
        _app = b.Build();
        _app.UseWebSockets();
        _app.MapGet("/", () => Results.Bytes(_html, "text/html; charset=utf-8"));
        _app.Map("/ws", Socket);
        _app.StartAsync().GetAwaiter().GetResult(); // يرمي استثناء لو المنفذ مشغول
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
