using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Amr3DBridge.Core;
namespace Amr3DBridge;

/// <summary>
/// ضبط الأزرار على رسم دراع: كل زر فيه مكتوب اسمه والزر اللي بيعمله في Xbox.
/// الضغط على زر في الدراع الحقيقي بينوّره في الرسم ويختاره (لو الخيار مفعّل)، وبعدين تختار زر Xbox المقابل.
/// </summary>
public partial class MappingWindow : Window
{
    readonly BridgeManager _m; readonly int _slot;
    readonly Border[] _hot = new Border[16];
    readonly TextBlock[] _src = new TextBlock[16];
    readonly TextBlock[] _dst = new TextBlock[16];
    readonly Color?[] _tint = new Color?[16];
    readonly bool[] _pressed = new bool[16];
    readonly Dictionary<XBtn, Border> _chips = new();
    readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromMilliseconds(30) };
    bool[] _prev = new bool[16];
    int _sel;

    static Brush Br(string hex) => (Brush)new BrushConverter().ConvertFrom(hex)!;
    static string XLabel(XBtn t) => t switch
    {
        XBtn.None => "—", XBtn.Up => "D↑", XBtn.Down => "D↓", XBtn.Left => "D←", XBtn.Right => "D→", _ => t.ToString()
    };

    public MappingWindow(BridgeManager m, int slot)
    {
        InitializeComponent(); _m = m; _slot = slot;
        Title = Head.Text = $"ضبط أزرار Player {slot + 1}";
        DrawController();
        BuildChips();
        Select((int)Ds4Button.Cross);
        _t.Tick += (_, _) => Tick();
        _t.Start();
        Closed += (_, _) => _t.Stop();
    }

    // ------------------------------------------------------------------ رسم الدراع

    void DrawController()
    {
        Geometry body = new RectangleGeometry(new Rect(120, 120, 560, 240), 100, 100);
        body = Geometry.Combine(body, new EllipseGeometry(new Point(215, 340), 105, 120), GeometryCombineMode.Union, null);
        body = Geometry.Combine(body, new EllipseGeometry(new Point(585, 340), 105, 120), GeometryCombineMode.Union, null);
        Pad.Children.Add(new System.Windows.Shapes.Path { Data = body, Fill = Br("#1C1C1C"), Stroke = Br("#4A4A4A"), StrokeThickness = 3 });

        // L2 / R2 تنتقل كما هي (محوّر تناظري) فمعروضة بس
        foreach (var (x, name) in new[] { (200.0, "L2 → LT"), (600.0, "R2 → RT") })
        {
            var b = new Border { Width = 140, Height = 44, CornerRadius = new CornerRadius(14), Background = Br("#151515"), BorderBrush = Br("#333333"), BorderThickness = new Thickness(2),
                Child = new TextBlock { Text = name, FontSize = 14, Foreground = Br("#777777"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            Canvas.SetLeft(b, x - 70); Canvas.SetTop(b, 8); Pad.Children.Add(b);
        }

        Hot(Ds4Button.L1, 200, 82, 150, 40, "L1");
        Hot(Ds4Button.R1, 600, 82, 150, 40, "R1");
        Hot(Ds4Button.Touchpad, 400, 165, 200, 90, "TOUCHPAD", 15);
        Hot(Ds4Button.Share, 262, 150, 70, 36, "SHARE", 10);
        Hot(Ds4Button.Options, 538, 150, 70, 36, "OPTIONS", 10);

        Hot(Ds4Button.Up, 225, 168, 46, 46, "↑", 18);
        Hot(Ds4Button.Down, 225, 262, 46, 46, "↓", 18);
        Hot(Ds4Button.Left, 178, 215, 46, 46, "←", 18);
        Hot(Ds4Button.Right, 272, 215, 46, 46, "→", 18);

        Hot(Ds4Button.Triangle, 575, 158, 58, 58, "△", 22, Color.FromRgb(0x34, 0xD3, 0x99), round: true);
        Hot(Ds4Button.Square, 518, 215, 58, 58, "□", 22, Color.FromRgb(0xF4, 0x72, 0xB6), round: true);
        Hot(Ds4Button.Circle, 632, 215, 58, 58, "○", 22, Color.FromRgb(0xF8, 0x71, 0x71), round: true);
        Hot(Ds4Button.Cross, 575, 272, 58, 58, "✕", 22, Color.FromRgb(0x60, 0xA5, 0xFA), round: true);

        Hot(Ds4Button.PS, 400, 262, 50, 50, "PS", 16, round: true);
        Hot(Ds4Button.L3, 310, 335, 86, 86, "L3", 18, round: true);
        Hot(Ds4Button.R3, 490, 335, 86, 86, "R3", 18, round: true);
    }

    void Hot(Ds4Button button, double cx, double cy, double w, double h, string glyph, double size = 14, Color? tint = null, bool round = false)
    {
        int i = (int)button;
        var src = new TextBlock { Text = glyph, FontSize = size, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Segoe UI Symbol"), HorizontalAlignment = HorizontalAlignment.Center };
        var dst = new TextBlock { FontSize = size >= 18 ? 11 : 9, HorizontalAlignment = HorizontalAlignment.Center };
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(src); sp.Children.Add(dst);
        var b = new Border
        {
            Width = w, Height = h, CornerRadius = new CornerRadius(round ? Math.Min(w, h) / 2 : 12), BorderThickness = new Thickness(2),
            Child = sp, Cursor = Cursors.Hand
        };
        b.MouseLeftButtonUp += (_, _) => Select(i);
        Canvas.SetLeft(b, cx - w / 2); Canvas.SetTop(b, cy - h / 2);
        Pad.Children.Add(b);
        _hot[i] = b; _src[i] = src; _dst[i] = dst; _tint[i] = tint;
    }

    // ------------------------------------------------------------------ أزرار Xbox المقابلة

    void BuildChips()
    {
        foreach (var t in Enum.GetValues<XBtn>())
        {
            var chip = new Border
            {
                MinWidth = 64, Height = 38, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Margin = new Thickness(0, 0, 8, 8),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = t == XBtn.None ? "بلا" : XLabel(t), FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(12, 0, 12, 0),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            var target = t;
            chip.MouseLeftButtonUp += (_, _) => { _m.SetMap(_slot, _sel, target); Refresh(); };
            _chips[t] = chip; Chips.Children.Add(chip);
        }
    }

    static Color Accent(XBtn t) => t switch
    {
        XBtn.A => Color.FromRgb(0x7B, 0xD0, 0x6B), XBtn.B => Color.FromRgb(0xF2, 0x6B, 0x6B),
        XBtn.X => Color.FromRgb(0x6B, 0xA6, 0xF2), XBtn.Y => Color.FromRgb(0xF2, 0xC9, 0x4C),
        _ => Color.FromRgb(0xF2, 0xED, 0xAE)
    };

    // ------------------------------------------------------------------ الحالة

    void Select(int i) { _sel = i; Refresh(); }

    void Refresh()
    {
        var map = _m.Maps[_slot];
        for (int i = 0; i < 16; i++) { _dst[i].Text = "→ " + XLabel(map[i]); Paint(i); }
        SelText.Text = $"{Layouts.Label((Ds4Button)_sel)}   →   {XLabel(map[_sel])}     (اختار زر Xbox:)";
        foreach (var (t, chip) in _chips)
        {
            bool on = map[_sel] == t;
            chip.Background = on ? Br("#F7941D") : Br("#262626");
            chip.BorderBrush = on ? Br("#FFC857") : Br("#4A4A4A");
            ((TextBlock)chip.Child).Foreground = on ? Br("#141414") : new SolidColorBrush(Accent(t));
        }
    }

    void Paint(int i)
    {
        bool p = _pressed[i], s = i == _sel;
        _hot[i].Background = Br(p ? "#F7941D" : "#262626");
        _hot[i].BorderBrush = s ? Brushes.White : Br("#4A4A4A");
        _hot[i].BorderThickness = new Thickness(s ? 3 : 2);
        _src[i].Foreground = p ? Br("#141414") : (_tint[i] is Color c ? new SolidColorBrush(c) : Br("#F2EDAE"));
        _dst[i].Foreground = p ? Br("#141414") : Br("#9A9A9A");
    }

    /// <summary>كل 30ms: يقرأ حالة الدراع الحقيقي وينوّر الزر المضغوط في الرسم.</summary>
    void Tick()
    {
        bool has = _m.Device(_slot) != null;
        string hint = has
            ? "اضغط أي زر على دراعك الحقيقي وهيتنوّر ويتحدد هنا، ثم اختار زر Xbox المقابل له بالأسفل (التغيير فوري)."
            : "لا يوجد دراع على هذا اللاعب. اضغط على أي زر في الرسم لاختياره، ثم اختار زر Xbox المقابل بالأسفل.";
        if (Hint.Text != hint) Hint.Text = hint;

        var down = has ? Layouts.Pressed(_m.LastState(_slot)) : new bool[16];
        for (int i = 0; i < 16; i++)
        {
            if (down[i] != _prev[i]) { _pressed[i] = down[i]; Paint(i); }
            if (down[i] && !_prev[i] && AutoSel.IsChecked == true && i != _sel) Select(i);
        }
        _prev = down;
    }

    void Default_Click(object s, RoutedEventArgs e) { _m.SetLayout(_slot, Layouts.Default()); Refresh(); }
    void Nintendo_Click(object s, RoutedEventArgs e) { _m.SetLayout(_slot, Layouts.Nintendo()); Refresh(); }
    void CopyAll_Click(object s, RoutedEventArgs e) => _m.CopyMapToAll(_slot);
    void Close_Click(object s, RoutedEventArgs e) => Close();
}
