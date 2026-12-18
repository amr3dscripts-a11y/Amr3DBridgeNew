namespace Amr3DBridge.Core;

public enum Ds4Button { Cross, Circle, Square, Triangle, L1, R1, L3, R3, Share, Options, PS, Touchpad, Up, Down, Left, Right }
public enum XBtn { None, A, B, X, Y, LB, RB, Back, Start, LS, RS, Guide, Up, Down, Left, Right }

public static class Layouts
{
    public static XBtn[] Default() => new[] { XBtn.A, XBtn.B, XBtn.X, XBtn.Y, XBtn.LB, XBtn.RB, XBtn.LS, XBtn.RS, XBtn.Back, XBtn.Start, XBtn.Guide, XBtn.Back, XBtn.Up, XBtn.Down, XBtn.Left, XBtn.Right };
    /// <summary>تخطيط نينتندو: تبديل A↔B و X↔Y.</summary>
    public static XBtn[] Nintendo() { var m = Default(); m[0] = XBtn.B; m[1] = XBtn.A; m[2] = XBtn.Y; m[3] = XBtn.X; return m; }

    public static string Label(Ds4Button b) => b switch
    {
        Ds4Button.Cross => "✕  Cross", Ds4Button.Circle => "○  Circle", Ds4Button.Square => "□  Square", Ds4Button.Triangle => "△  Triangle",
        Ds4Button.Share => "Share", Ds4Button.Options => "Options", Ds4Button.PS => "PS", Ds4Button.Touchpad => "Touchpad",
        Ds4Button.Up => "D-Pad ↑", Ds4Button.Down => "D-Pad ↓", Ds4Button.Left => "D-Pad ←", Ds4Button.Right => "D-Pad →", _ => b.ToString()
    };

    /// <summary>حالة كل زر بنفس ترتيب Ds4Button.</summary>
    public static bool[] Pressed(Ds4State s)
    {
        int h = s.B5 & 0x0F;
        return new[]
        {
            (s.B5 & 0x20) != 0, (s.B5 & 0x40) != 0, (s.B5 & 0x10) != 0, (s.B5 & 0x80) != 0,
            (s.B6 & 0x01) != 0, (s.B6 & 0x02) != 0, (s.B6 & 0x40) != 0, (s.B6 & 0x80) != 0,
            (s.B6 & 0x10) != 0, (s.B6 & 0x20) != 0, (s.B7 & 0x01) != 0, (s.B7 & 0x02) != 0,
            h is 7 or 0 or 1, h is 3 or 4 or 5, h is 5 or 6 or 7, h is 1 or 2 or 3
        };
    }
}
