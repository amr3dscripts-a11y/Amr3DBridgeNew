using System.IO;
using System.Text.Json;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
namespace Amr3DBridge.Core;

/// <summary>يربط حتى 4 دراعات (PS4 أو Amr3D stick على الموبايل) بـ 4 دراعات Xbox 360 افتراضية مع ضبط الأزرار والألوان.</summary>
public sealed class BridgeManager : IDisposable
{
    public const int Slots = 4;
    sealed class SlotCfg { public int[] Color { get; set; } = new int[3]; public int[] Map { get; set; } = new int[16]; }

    readonly ViGEmClient _client = new();
    readonly IXbox360Controller[] _pads = new IXbox360Controller[Slots];
    readonly IPad?[] _devs = new IPad?[Slots];
    readonly Dictionary<string, IPad> _open = new();
    readonly object _lock = new();
    readonly Ds4State[] _last = Enumerable.Repeat(new Ds4State(128, 128, 128, 128, 8, 0, 0, 0, 0), Slots).ToArray();
    readonly Timer _scan;
    static readonly Ds4State Neutral = new(128, 128, 128, 128, 8, 0, 0, 0, 0);
    static readonly Xbox360Button[] V = { null!, Xbox360Button.A, Xbox360Button.B, Xbox360Button.X, Xbox360Button.Y, Xbox360Button.LeftShoulder, Xbox360Button.RightShoulder,
        Xbox360Button.Back, Xbox360Button.Start, Xbox360Button.LeftThumb, Xbox360Button.RightThumb, Xbox360Button.Guide, Xbox360Button.Up, Xbox360Button.Down, Xbox360Button.Left, Xbox360Button.Right };
    static readonly string SettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Amr3DBridge", "settings.json");

    public Rgb[] Colors { get; } = { new(0xF7, 0x94, 0x1D), new(0xB9, 0x60, 0x5F), new(0xF2, 0xED, 0xAE), new(0x2F, 0x80, 0xED) };
    public XBtn[][] Maps { get; } = Enumerable.Range(0, Slots).Select(_ => Layouts.Default()).ToArray();
    /// <summary>صحيح لو فيه دراع ظاهر للنظام لكن تعذر فتحه.</summary>
    public volatile bool OpenFailed;
    static readonly string HidePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Amr3DBridge", "hide.txt");
    bool _hideOriginal = true;
    /// <summary>إخفاء الدراع الأصلي (PS4 / موبايل بلوتوث) عن الألعاب عشان ما تقراش مرتين. محتاج HidHide.</summary>
    public bool HideOriginal
    {
        get => _hideOriginal;
        set { _hideOriginal = value; try { Directory.CreateDirectory(Path.GetDirectoryName(HidePath)!); File.WriteAllText(HidePath, value ? "1" : "0"); } catch { } }
    }

    public BridgeManager(WifiServer? wifi = null)
    {
        try
        {
            var cfg = JsonSerializer.Deserialize<SlotCfg[]>(File.ReadAllText(SettingsPath));
            for (int i = 0; cfg != null && i < Math.Min(Slots, cfg.Length); i++)
            {
                Colors[i] = new((byte)cfg[i].Color[0], (byte)cfg[i].Color[1], (byte)cfg[i].Color[2]);
                if (cfg[i].Map.Length == 16) Maps[i] = cfg[i].Map.Select(x => (XBtn)x).ToArray();
            }
        }
        catch { }
        try { if (File.Exists(HidePath)) _hideOriginal = File.ReadAllText(HidePath).Trim() != "0"; } catch { }
        for (int i = 0; i < Slots; i++)
        {
            int idx = i;
            _pads[i] = _client.CreateXbox360Controller();
            _pads[i].AutoSubmitReport = false;
            _pads[i].FeedbackReceived += (_, e) => _devs[idx]?.SetRumble(e.SmallMotor, e.LargeMotor);
            _pads[i].Connect(); // الترتيب = رقم XInput
        }
        if (wifi != null) wifi.Attach = TryAttach; // الخادم نفسه بيملكه NetHub
        _scan = new Timer(_ => Scan(), null, 0, 1000);
    }

    /// <summary>يربط دراع واي فاي بأول خانة فاضية. يرجع false لو الخانات كلها مشغولة.</summary>
    bool TryAttach(WifiPad d)
    {
        lock (_lock)
        {
            if (_open.TryGetValue(d.Path, out var old) && !ReferenceEquals(old, d))
            {
                _open.Remove(d.Path);
                for (int i = 0; i < Slots; i++) if (_devs[i] == old) _devs[i] = null;
                old.Dispose();
            }
            int slot = Array.FindIndex(_devs, x => x == null);
            if (slot < 0) return false;
            d.StateChanged += OnState; d.Disconnected += OnGone;
            _open[d.Path] = d; _devs[slot] = d; d.SetLight(Colors[slot]);
            return true;
        }
    }

    public IPad? Device(int slot) { lock (_lock) return _devs[slot]; }

    /// <summary>آخر حالة خام وصلت من الدراع في الخانة (لعرضها لحظيًا في نافذة ضبط الأزرار).</summary>
    public Ds4State LastState(int slot) { lock (_lock) return _devs[slot] == null ? Neutral : _last[slot]; }

    void Scan()
    {
        bool failed = false;
        var wanted = new List<string>();
        lock (_lock)
        {
            foreach (var hd in PadFinder.Find())
            {
                if (_open.ContainsKey(hd.DevicePath)) continue;
                int slot = Array.FindIndex(_devs, x => x == null);
                if (slot < 0) break;
                var d = PadFinder.Open(hd);
                if (d == null) { failed = true; continue; }
                d.StateChanged += OnState; d.Disconnected += OnGone;
                _open[hd.DevicePath] = d; _devs[slot] = d; d.SetLight(Colors[slot]);
            }
        }
        lock (_lock)
        {
            // نخفي بس الدراعات الأصلية اللي في وضع "تحويل لـ Xbox 360" (في الوضع العادي اللعبة لازم تشوفه)
            if (_hideOriginal)
                foreach (var d in _open.Values)
                    if (d is not WifiPad && !d.Passthrough && HidHider.InstanceOf(d.Path) is { } inst) wanted.Add(inst);
        }
        HidHider.Sync(wanted);
        OpenFailed = failed;
    }

    /// <summary>إعادة اتصال كاملة بكل الدراعات (للاستخدام لو دراع علق أو تعذر الوصول إليه).</summary>
    public void Rescan()
    {
        List<IPad> old;
        lock (_lock)
        {
            old = _open.Values.ToList(); _open.Clear();
            for (int i = 0; i < Slots; i++) { _devs[i] = null; Apply(_pads[i], Neutral, Maps[i]); }
        }
        foreach (var d in old) d.Dispose();
        Thread.Sleep(500);
        Scan();
    }

    void OnGone(IPad d)
    {
        lock (_lock)
        {
            if (_open.TryGetValue(d.Path, out var cur) && cur == d) _open.Remove(d.Path);
            for (int i = 0; i < Slots; i++) if (_devs[i] == d) { _devs[i] = null; Apply(_pads[i], Neutral, Maps[i]); }
        }
        d.Dispose();
    }

    void OnState(IPad d, Ds4State s)
    {
        int slot = -1;
        lock (_lock) { slot = Array.IndexOf(_devs, d); if (slot >= 0) _last[slot] = s; }
        if (slot >= 0) Apply(_pads[slot], d.Passthrough ? Neutral : s, Maps[slot]); // وضع "دراع عادي": الدراع الافتراضي يفضل ساكن
    }

    static short X(byte v) => (short)Math.Clamp((v - 128) * 257, -32768, 32767);
    static short Y(byte v) => (short)Math.Clamp((128 - v) * 257, -32768, 32767);

    static void Apply(IXbox360Controller p, Ds4State s, XBtn[] map)
    {
        var down = Layouts.Pressed(s);
        var outv = new bool[V.Length];
        for (int i = 0; i < 16; i++) if (down[i] && map[i] != XBtn.None) outv[(int)map[i]] = true;
        for (int i = 1; i < V.Length; i++) p.SetButtonState(V[i], outv[i]);
        p.SetAxisValue(Xbox360Axis.LeftThumbX, X(s.LX)); p.SetAxisValue(Xbox360Axis.LeftThumbY, Y(s.LY));
        p.SetAxisValue(Xbox360Axis.RightThumbX, X(s.RX)); p.SetAxisValue(Xbox360Axis.RightThumbY, Y(s.RY));
        p.SetSliderValue(Xbox360Slider.LeftTrigger, s.L2); p.SetSliderValue(Xbox360Slider.RightTrigger, s.R2);
        p.SubmitReport();
    }

    /// <summary>تبديل الدراعين بين خانتين (مثلاً Player 1 مع Player 3).</summary>
    public void Swap(int a, int b)
    {
        if (a == b) return;
        lock (_lock)
        {
            (_devs[a], _devs[b]) = (_devs[b], _devs[a]);
            foreach (int i in new[] { a, b }) { _devs[i]?.SetLight(Colors[i]); if (_devs[i] == null) Apply(_pads[i], Neutral, Maps[i]); }
        }
    }

    public void SetColor(int slot, Rgb c) { Colors[slot] = c; Device(slot)?.SetLight(c); Save(); }
    public void SetMap(int slot, int button, XBtn target) { Maps[slot][button] = target; Save(); }
    public void SetLayout(int slot, XBtn[] layout) { Maps[slot] = layout; Save(); }
    public void CopyMapToAll(int slot) { for (int i = 0; i < Slots; i++) Maps[i] = (XBtn[])Maps[slot].Clone(); Save(); }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var cfg = Enumerable.Range(0, Slots).Select(i => new SlotCfg { Color = new int[] { Colors[i].R, Colors[i].G, Colors[i].B }, Map = Maps[i].Select(x => (int)x).ToArray() });
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(cfg));
        }
        catch { }
    }

    public void TestRumble(int slot)
    {
        var d = Device(slot); if (d == null) return;
        d.SetRumble(180, 180);
        Task.Delay(400).ContinueWith(_ => d.SetRumble(0, 0));
    }

    public void Dispose()
    {
        _scan.Dispose();
        try { HidHider.ReleaseAll(); } catch { }
        lock (_lock) foreach (var d in _open.Values) d.Dispose();
        foreach (var p in _pads) p.Disconnect();
        _client.Dispose();
    }
}
