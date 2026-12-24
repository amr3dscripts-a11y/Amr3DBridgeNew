using System.IO;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
namespace Amr3DBridge.Core;

/// <summary>
/// المايك اللاسلكي: يستقبل صوت الموبايل (48kHz أحادي PCM16) من <see cref="WifiServer"/>، يعزل الضوضاء،
/// ويطلّعه على جهاز صوت للإخراج (يُفضَّل جهاز وهمي مثل "CABLE Input" فيظهر لباقي البرامج كمايك).
/// </summary>
public sealed class MicEngine : IDisposable
{
    public sealed record Dev(string Id, string Name);
    sealed class Cfg { public string? OutputId { get; set; } public bool Suppress { get; set; } = true; public int Strength { get; set; } = 100; public int GainDb { get; set; } public int Ver { get; set; }
        public bool EqOn { get; set; } = true; public int EqBass { get; set; } = -2; public int EqWarm { get; set; } = -6; public int EqClar { get; set; } = 6; public int EqAir { get; set; } = 4; }
    static readonly string CfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Amr3DBridge", "mic.json");

    readonly NoiseSuppressor _ns = new();
    readonly RnnoiseDenoiser? _rn;
    readonly Equalizer _eq = new();
    bool _eqOn = true;
    int _eqBass = -2, _eqWarm = -6, _eqClar = 6, _eqAir = 4;
    readonly float[] _prevIn = new float[NoiseSuppressor.Hop];
    float _gain = 1f;
    int _gainDb;
    readonly object _lock = new();
    readonly List<float> _acc = new();
    readonly float[] _hopIn = new float[NoiseSuppressor.Hop], _hopOut = new float[NoiseSuppressor.Hop];
    BufferedWaveProvider? _buf;
    WasapiOut? _out;
    MMDevice? _dev;
    string? _outputId;
    bool _suppress = true;
    int _strength = 100;

    public volatile float InLevel, OutLevel;
    public long LastPacket { get; private set; }
    public string? OutputError { get; private set; }
    public string? OutputName => _dev?.FriendlyName;
    public string? OutputId => _outputId;
    public bool Active => LastPacket != 0 && Environment.TickCount64 - LastPacket < 2000;

    /// <summary>اسم محرك العزل الشغال حاليًا.</summary>
    public string Engine => _rn != null ? "RNNoise (ذكاء اصطناعي)" : "العازل المدمج (احتياطي)";
    public string? EngineNote => _rn != null ? null : RnnoiseDenoiser.LoadError;

    /// <summary>كسب بعد العزل بالديسيبل (-12..+30).</summary>
    public int GainDb { get => _gainDb; set { _gainDb = Math.Clamp(value, -12, 30); _gain = (float)Math.Pow(10, _gainDb / 20.0); Save(); } }

    public bool EqOn => _eqOn;
    public int EqBass => _eqBass; public int EqWarm => _eqWarm; public int EqClarity => _eqClar; public int EqAir => _eqAir;
    /// <summary>معادل الصوت: باص / دفء / وضوح / هواء (ديسيبل، -10..+10).</summary>
    public void SetEq(bool on, int bass, int warm, int clarity, int air)
    {
        lock (_lock)
        {
            _eqOn = on; _eqBass = Math.Clamp(bass, -10, 10); _eqWarm = Math.Clamp(warm, -10, 10); _eqClar = Math.Clamp(clarity, -10, 10); _eqAir = Math.Clamp(air, -10, 10);
            _eq.Configure(_eqBass, _eqWarm, _eqClar, _eqAir);
        }
        Save();
    }

    public bool Suppress { get => _suppress; set { _suppress = value; Save(); } }
    public int Strength
    {
        get => _strength;
        set { _strength = Math.Clamp(value, 0, 100); _ns.MinGain = (float)Math.Pow(10, -(6 + 29 * _strength / 100.0) / 20); Save(); }
    }

    public MicEngine()
    {
        try
        {
            var c = JsonSerializer.Deserialize<Cfg>(File.ReadAllText(CfgPath));
            if (c != null)
            {
                _outputId = c.OutputId; _suppress = c.Suppress;
                _strength = c.Ver < 2 ? 100 : Math.Clamp(c.Strength, 0, 100); // القوة الافتراضية القديمة كانت أضعف من اللازم
                _gainDb = Math.Clamp(c.GainDb, -12, 30);
                if (c.Ver >= 4) { _eqOn = c.EqOn; _eqBass = Math.Clamp(c.EqBass, -10, 10); _eqWarm = Math.Clamp(c.EqWarm, -10, 10); _eqClar = Math.Clamp(c.EqClar, -10, 10); _eqAir = Math.Clamp(c.EqAir, -10, 10); }
            }
        }
        catch { }
        _gain = (float)Math.Pow(10, _gainDb / 20.0);
        _eq.Configure(_eqBass, _eqWarm, _eqClar, _eqAir);
        try { if (RnnoiseDenoiser.Available) _rn = new RnnoiseDenoiser(); } catch { _rn = null; }
        _ns.MinGain = (float)Math.Pow(10, -(6 + 29 * _strength / 100.0) / 20);
        try
        {
            var devs = Devices();
            var pick = devs.FirstOrDefault(d => d.Id == _outputId)
                       ?? devs.FirstOrDefault(d => d.Name.Contains(MicDriver.Marker, StringComparison.OrdinalIgnoreCase))
                       ?? devs.FirstOrDefault(d => d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));
            if (pick != null) SetOutput(pick.Id, save: false);
        }
        catch { }
    }

    public static List<Dev> Devices()
    {
        using var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
            .Select(d => new Dev(d.ID, d.FriendlyName)).ToList();
    }

    /// <summary>يختار جهاز الإخراج (null = بدون إخراج).</summary>
    public void SetOutput(string? id, bool save = true)
    {
        lock (_lock)
        {
            try { _out?.Stop(); } catch { }
            _out?.Dispose(); _out = null; _buf = null;
            _dev?.Dispose(); _dev = null; OutputError = null; _outputId = id;
            if (id != null)
            {
                try
                {
                    using var en = new MMDeviceEnumerator();
                    _dev = en.GetDevice(id);
                    _buf = new BufferedWaveProvider(new WaveFormat(48000, 16, 1))
                    {
                        BufferDuration = TimeSpan.FromMilliseconds(400), DiscardOnBufferOverflow = true, ReadFully = true
                    };
                    var mix = _dev.AudioClient.MixFormat;
                    ISampleProvider sp = _buf.ToSampleProvider();
                    if (mix.Channels >= 2) sp = new MonoToStereoSampleProvider(sp);
                    if (mix.SampleRate != 48000) sp = new WdlResamplingSampleProvider(sp, mix.SampleRate);
                    _out = new WasapiOut(_dev, AudioClientShareMode.Shared, true, 50);
                    try { _out.Init(sp.ToWaveProvider()); }
                    catch { _out.Dispose(); _out = new WasapiOut(_dev, AudioClientShareMode.Shared, true, 50); _out.Init(sp.ToWaveProvider16()); }
                    _out.Play();
                }
                catch (Exception ex)
                {
                    OutputError = ex.Message;
                    try { _out?.Dispose(); } catch { }
                    _out = null; _buf = null;
                }
            }
        }
        if (save) Save();
    }

    /// <summary>يُستدعى من خيط الاستقبال: PCM16 little endian، أحادي 48kHz.</summary>
    public void OnAudio(byte[] b, int offset, int count)
    {
        LastPacket = Environment.TickCount64;
        int samples = count / 2;
        lock (_lock)
        {
            for (int i = 0; i < samples; i++) _acc.Add((short)(b[offset + i * 2] | (b[offset + i * 2 + 1] << 8)) / 32768f);
            int pos = 0;
            while (_acc.Count - pos >= NoiseSuppressor.Hop)
            {
                _acc.CopyTo(pos, _hopIn, 0, NoiseSuppressor.Hop);
                pos += NoiseSuppressor.Hop;
                if (!_suppress) Array.Copy(_hopIn, _hopOut, NoiseSuppressor.Hop);
                else if (_rn != null)
                {
                    _rn.Process(_hopIn, _hopOut);
                    float w = Math.Min(1f, _strength / 90f); // 90% فما فوق = عزل كامل
                    // RNNoise بيتأخر 10ms (480 عيّنة). لو خلطنا الصوت الأصلي من غير تأخير بيطلع صدى فلتر (comb) = صوت «أنبوب».
                    // فبنخلط مع الإطار السابق عشان يتطابق التوقيت.
                    if (w < 1f) for (int i = 0; i < NoiseSuppressor.Hop; i++) _hopOut[i] = _hopOut[i] * w + _prevIn[i] * (1 - w);
                    Array.Copy(_hopIn, _prevIn, NoiseSuppressor.Hop);
                }
                else _ns.Process(_hopIn, _hopOut);
                Emit(_hopIn, _hopOut);
            }
            if (pos > 0) _acc.RemoveRange(0, pos);
            if (_acc.Count > NoiseSuppressor.Hop * 20) _acc.Clear();
        }
    }

    void Emit(float[] input, float[] output)
    {
        float pi = 0, po = 0;
        var pcm = new byte[NoiseSuppressor.Hop * 2];
        for (int i = 0; i < NoiseSuppressor.Hop; i++)
        {
            pi = Math.Max(pi, Math.Abs(input[i]));
            float v = SoftClip((_eqOn ? _eq.Process(output[i]) : output[i]) * _gain);
            po = Math.Max(po, Math.Abs(v));
            short s = (short)(v * 32767f);
            pcm[i * 2] = (byte)(s & 0xFF); pcm[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
        InLevel = Math.Max(pi, InLevel * 0.85f);
        OutLevel = Math.Max(po, OutLevel * 0.85f);
        var buf = _buf;
        if (buf == null) return;
        if (buf.BufferedDuration.TotalMilliseconds > 200) buf.ClearBuffer(); // لو اتأخّرنا نرمي المتراكم بدل ما يزيد التأخير
        buf.AddSamples(pcm, 0, pcm.Length);
    }

    static float SoftClip(float x)
    {
        float a = Math.Abs(x);
        if (a <= 0.7f) return x; // ركبة أبكر وأنعم: بتحمي من التشويه (clipping) لو الكسب عالي
        float y = 0.7f + 0.3f * MathF.Tanh((a - 0.7f) / 0.3f);
        return x < 0 ? -y : y;
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CfgPath)!);
            File.WriteAllText(CfgPath, JsonSerializer.Serialize(new Cfg { OutputId = _outputId, Suppress = _suppress, Strength = _strength, GainDb = _gainDb, Ver = 4, EqOn = _eqOn, EqBass = _eqBass, EqWarm = _eqWarm, EqClar = _eqClar, EqAir = _eqAir }));
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _out?.Stop(); } catch { }
            _out?.Dispose(); _out = null; _dev?.Dispose(); _dev = null;
            _rn?.Dispose();
        }
    }
}
