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
    sealed class Cfg { public string? OutputId { get; set; } public bool Suppress { get; set; } = true; public int Strength { get; set; } = 70; }
    static readonly string CfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Amr3DBridge", "mic.json");

    readonly NoiseSuppressor _ns = new();
    readonly object _lock = new();
    readonly List<float> _acc = new();
    readonly float[] _hopIn = new float[NoiseSuppressor.Hop], _hopOut = new float[NoiseSuppressor.Hop];
    BufferedWaveProvider? _buf;
    WasapiOut? _out;
    MMDevice? _dev;
    string? _outputId;
    bool _suppress = true;
    int _strength = 70;

    public volatile float InLevel, OutLevel;
    public long LastPacket { get; private set; }
    public string? OutputError { get; private set; }
    public string? OutputName => _dev?.FriendlyName;
    public string? OutputId => _outputId;
    public bool Active => LastPacket != 0 && Environment.TickCount64 - LastPacket < 2000;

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
            if (c != null) { _outputId = c.OutputId; _suppress = c.Suppress; _strength = Math.Clamp(c.Strength, 0, 100); }
        }
        catch { }
        _ns.MinGain = (float)Math.Pow(10, -(6 + 29 * _strength / 100.0) / 20);
        try
        {
            var devs = Devices();
            var pick = devs.FirstOrDefault(d => d.Id == _outputId)
                       ?? devs.FirstOrDefault(d => d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
                       ?? devs.FirstOrDefault(d => d.Name.Contains("Amr3D", StringComparison.OrdinalIgnoreCase));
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
                if (_suppress) _ns.Process(_hopIn, _hopOut); else Array.Copy(_hopIn, _hopOut, NoiseSuppressor.Hop);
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
            float v = Math.Clamp(output[i], -1f, 1f);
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

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CfgPath)!);
            File.WriteAllText(CfgPath, JsonSerializer.Serialize(new Cfg { OutputId = _outputId, Suppress = _suppress, Strength = _strength }));
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _out?.Stop(); } catch { }
            _out?.Dispose(); _out = null; _dev?.Dispose(); _dev = null;
        }
    }
}
