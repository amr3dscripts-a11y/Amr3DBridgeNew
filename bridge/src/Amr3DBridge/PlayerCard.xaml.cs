using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
namespace Amr3DBridge;

public partial class PlayerCard : UserControl
{
    bool _lock;
    int _index;
    public event Action<Color>? ColorChanged;
    public event Action? Rumble, MapClicked;
    public event Action<int>? SwapWith;
    static readonly string[] PresetHex = { "#F7941D", "#B9605F", "#F2EDAE", "#2F80ED", "#27AE60", "#9B59B6", "#FFFFFF" };

    public PlayerCard()
    {
        InitializeComponent();
        foreach (var hex in PresetHex)
        {
            var col = (Color)ColorConverter.ConvertFromString(hex);
            var dot = new Ellipse { Width = 26, Height = 26, Margin = new Thickness(0, 0, 8, 0), Fill = new SolidColorBrush(col), Cursor = Cursors.Hand,
                Effect = new DropShadowEffect { Color = col, BlurRadius = 6, ShadowDepth = 0, Opacity = 0.5 } };
            dot.MouseLeftButtonUp += (_, _) => { SetColor(col); ColorChanged?.Invoke(col); };
            Presets.Children.Add(dot);
        }
    }

    public void Init(int index, Color c)
    {
        _index = index; TitleText.Text = "Player " + (index + 1);
        for (int j = 0; j < 4; j++)
        {
            if (j == index) continue;
            int other = j;
            var b = new Button { Content = "P" + (j + 1), Padding = new Thickness(10, 3, 10, 3), FontSize = 12, Margin = new Thickness(0, 0, 6, 0) };
            b.Click += (_, _) => SwapWith?.Invoke(other);
            SwapRow.Children.Add(b);
        }
        SetColor(c);
    }

    public void SetColor(Color c)
    {
        _lock = true; SR.Value = c.R; SG.Value = c.G; SB.Value = c.B; _lock = false;
        ApplyGlow(c);
    }

    void ApplyGlow(Color c)
    {
        Preview.Fill = new SolidColorBrush(c);
        Preview.Effect = new DropShadowEffect { Color = c, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.7 };
    }

    public void Update(bool connected, string kind, int battery, bool charging)
    {
        StatusText.Text = connected ? "متصل - " + kind : "لا يوجد دراع";
        BatteryText.Text = connected && battery >= 0 ? $"البطارية: {battery}%" + (charging ? " ⚡" : "") : "";
        var glow = connected ? (Color)ColorConverter.ConvertFromString("#F7941D") : Color.FromRgb(0x55, 0x55, 0x55);
        ((DropShadowEffect)Glow.Effect).Color = glow;
        Frame.BorderBrush = connected ? (Brush)FindResource("Edge") : new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A));
    }

    void Slider_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_lock) return;
        var c = Color.FromRgb((byte)SR.Value, (byte)SG.Value, (byte)SB.Value);
        ApplyGlow(c); ColorChanged?.Invoke(c);
    }

    void Rumble_Click(object s, RoutedEventArgs e) => Rumble?.Invoke();
    void Map_Click(object s, RoutedEventArgs e) => MapClicked?.Invoke();
}
