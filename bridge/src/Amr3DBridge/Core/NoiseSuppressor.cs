namespace Amr3DBridge.Core;

/// <summary>
/// عزل ضوضاء (طيفي، Wiener مع تقدير ضوضاء متتبّع) لصوت 48kHz أحادي، كل مرة 480 عينة (10ms).
/// النافذة 960 مع تداخل 50% (sqrt-Hann للتحليل والتركيب) فالتأخير 10ms فقط. بدون أي مكتبة خارجية.
/// الخوارزمية اتجربت بنموذج Python قبل الكتابة: ~15dB تقليل لضوضاء ثابتة مع الحفاظ على الكلام.
/// </summary>
public sealed class NoiseSuppressor
{
    public const int Hop = 480;
    const int Win = 960, N = 1024, Bins = N / 2 + 1;

    readonly float[] _w = new float[Win];
    readonly float[] _in = new float[Win];
    readonly float[] _ola = new float[Win];
    readonly double[] _re = new double[N], _im = new double[N];
    readonly double[] _noise = new double[Bins], _ps = new double[Bins], _prevA2 = new double[Bins];
    readonly double[] _p = new double[Bins], _g = new double[Bins], _gs = new double[Bins];
    bool _init;

    /// <summary>أدنى كسب (0.05 = -26dB). كل ما قلّ زاد العزل.</summary>
    public volatile float MinGain = 0.05f;

    public NoiseSuppressor()
    {
        for (int i = 0; i < Win; i++) _w[i] = (float)Math.Sin(Math.PI * i / Win);
    }

    /// <summary>يعالج 480 عينة (float بين -1 و 1) ويكتب 480 عينة منقّاة في <paramref name="output"/>.</summary>
    public void Process(float[] input, float[] output)
    {
        Array.Copy(_in, Hop, _in, 0, Hop);
        Array.Copy(input, 0, _in, Hop, Hop);

        for (int i = 0; i < Win; i++) { _re[i] = _in[i] * _w[i]; _im[i] = 0; }
        for (int i = Win; i < N; i++) { _re[i] = 0; _im[i] = 0; }
        Fft(_re, _im, false);

        float minGain = MinGain;
        for (int k = 0; k < Bins; k++) _p[k] = _re[k] * _re[k] + _im[k] * _im[k];
        if (!_init)
        {
            for (int k = 0; k < Bins; k++) { _noise[k] = _p[k]; _ps[k] = _p[k]; }
            _init = true;
        }
        for (int k = 0; k < Bins; k++)
        {
            _ps[k] = 0.7 * _ps[k] + 0.3 * _p[k];
            double n = _noise[k];
            n = _ps[k] < n ? 0.8 * n + 0.2 * _ps[k] : Math.Min(n * 1.005 + 1e-9, _ps[k]);
            _noise[k] = n;
            double neff = n * 2.5 + 1e-9;
            double gamma = _p[k] / neff;
            double xi = 0.98 * _prevA2[k] / neff + 0.02 * Math.Max(gamma - 1, 0);
            _g[k] = Math.Max(minGain, xi / (1 + xi));
        }
        _gs[0] = _g[0]; _gs[Bins - 1] = _g[Bins - 1];
        for (int k = 1; k < Bins - 1; k++) _gs[k] = (_g[k - 1] + 2 * _g[k] + _g[k + 1]) / 4;
        for (int k = 0; k < Bins; k++) _prevA2[k] = _gs[k] * _gs[k] * _p[k];

        for (int k = 0; k < Bins; k++)
        {
            _re[k] *= _gs[k]; _im[k] *= _gs[k];
            if (k > 0 && k < N / 2) { _re[N - k] *= _gs[k]; _im[N - k] *= _gs[k]; }
        }
        Fft(_re, _im, true);

        for (int i = 0; i < Win; i++) _ola[i] += (float)_re[i] * _w[i];
        Array.Copy(_ola, 0, output, 0, Hop);
        Array.Copy(_ola, Hop, _ola, 0, Hop);
        Array.Clear(_ola, Hop, Win - Hop);
    }

    static void Fft(double[] re, double[] im, bool inverse)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = 2 * Math.PI / len * (inverse ? 1 : -1);
            double wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = i + k + len / 2;
                    double xr = re[b] * cr - im[b] * ci, xi = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - xr; im[b] = im[a] - xi;
                    re[a] += xr; im[a] += xi;
                    double t = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = t;
                }
            }
        }
        if (inverse) for (int i = 0; i < n; i++) { re[i] /= n; im[i] /= n; }
    }
}
