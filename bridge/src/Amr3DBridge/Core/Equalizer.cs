namespace Amr3DBridge.Core;

/// <summary>
/// معادل صوت للمايك (بعد عزل الضوضاء): فلتر قطع للترددات المنخفضة 80Hz + أربع نطاقات
/// (باص 180Hz، دفء 450Hz، وضوح 3.2kHz، هواء 8kHz). معادلات RBJ، 48kHz أحادي.
/// </summary>
public sealed class Equalizer
{
    sealed class Biquad
    {
        double b0 = 1, b1, b2, a1, a2, z1, z2;
        public bool Active;
        void Norm(double nb0, double nb1, double nb2, double a0, double na1, double na2)
        { b0 = nb0 / a0; b1 = nb1 / a0; b2 = nb2 / a0; a1 = na1 / a0; a2 = na2 / a0; }
        public void HighPass(double f0, double q, double sr)
        {
            double w = 2 * Math.PI * f0 / sr, c = Math.Cos(w), al = Math.Sin(w) / (2 * q);
            Norm((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + al, -2 * c, 1 - al); Active = true;
        }
        public void Peak(double f0, double gDb, double q, double sr)
        {
            Active = Math.Abs(gDb) > 0.01; if (!Active) return;
            double A = Math.Pow(10, gDb / 40), w = 2 * Math.PI * f0 / sr, c = Math.Cos(w), al = Math.Sin(w) / (2 * q);
            Norm(1 + al * A, -2 * c, 1 - al * A, 1 + al / A, -2 * c, 1 - al / A);
        }
        public void LowShelf(double f0, double gDb, double q, double sr)
        {
            Active = Math.Abs(gDb) > 0.01; if (!Active) return;
            double A = Math.Pow(10, gDb / 40), w = 2 * Math.PI * f0 / sr, c = Math.Cos(w), s = 2 * Math.Sqrt(A) * (Math.Sin(w) / (2 * q));
            Norm(A * ((A + 1) - (A - 1) * c + s), 2 * A * ((A - 1) - (A + 1) * c), A * ((A + 1) - (A - 1) * c - s),
                 (A + 1) + (A - 1) * c + s, -2 * ((A - 1) + (A + 1) * c), (A + 1) + (A - 1) * c - s);
        }
        public void HighShelf(double f0, double gDb, double q, double sr)
        {
            Active = Math.Abs(gDb) > 0.01; if (!Active) return;
            double A = Math.Pow(10, gDb / 40), w = 2 * Math.PI * f0 / sr, c = Math.Cos(w), s = 2 * Math.Sqrt(A) * (Math.Sin(w) / (2 * q));
            Norm(A * ((A + 1) + (A - 1) * c + s), -2 * A * ((A - 1) + (A + 1) * c), A * ((A + 1) + (A - 1) * c - s),
                 (A + 1) - (A - 1) * c + s, 2 * ((A - 1) - (A + 1) * c), (A + 1) - (A - 1) * c - s);
        }
        public float Process(float x)
        {
            double y = b0 * x + z1;
            z1 = b1 * x - a1 * y + z2;
            z2 = b2 * x - a2 * y;
            return (float)y;
        }
    }

    readonly Biquad _hp = new(), _bass = new(), _warm = new(), _clar = new(), _air = new();
    public const double Rate = 48000;

    /// <summary>القيم بالديسيبل (-10..+10 لكل نطاق).</summary>
    public void Configure(int bass, int warm, int clarity, int air)
    {
        _hp.HighPass(80, 0.707, Rate);
        _bass.LowShelf(180, bass, 0.707, Rate);
        _warm.Peak(450, warm, 0.6, Rate); // منطقة «الأنبوب/العلبة»: عريضة عشان تقص 250-900Hz
        _clar.Peak(3200, clarity, 0.9, Rate);
        _air.HighShelf(8000, air, 0.707, Rate);
    }

    public float Process(float x)
    {
        x = _hp.Process(x);
        if (_bass.Active) x = _bass.Process(x);
        if (_warm.Active) x = _warm.Process(x);
        if (_clar.Active) x = _clar.Process(x);
        if (_air.Active) x = _air.Process(x);
        return x;
    }
}
