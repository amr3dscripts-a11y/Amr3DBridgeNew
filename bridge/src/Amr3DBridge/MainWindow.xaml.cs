using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Amr3DBridge.Core;
namespace Amr3DBridge;

public partial class MainWindow : Window
{
    readonly BridgeManager? _b;
    readonly PlayerCard[] _c;
    readonly DispatcherTimer _ui = new() { Interval = TimeSpan.FromMilliseconds(500) };

    public MainWindow()
    {
        InitializeComponent();
        _c = new[] { P0, P1, P2, P3 };
        try
        {
            _b = new BridgeManager();
            BusStatus.Text = "✔ ViGEmBus يعمل - 4 دراعات افتراضية جاهزة   |   " + _b.WifiInfo;
            for (int i = 0; i < _c.Length; i++)
            {
                int idx = i; var col = _b.Colors[i];
                _c[i].Init(idx, Color.FromRgb(col.R, col.G, col.B));
                _c[i].ColorChanged += c => _b.SetColor(idx, new Rgb(c.R, c.G, c.B));
                _c[i].Rumble += () => _b.TestRumble(idx);
                _c[i].MapClicked += () => new MappingWindow(_b, idx) { Owner = this }.ShowDialog();
                _c[i].SwapWith += o => { _b.Swap(idx, o); Update(); };
            }
        }
        catch (Exception ex)
        {
            BusStatus.Foreground = (Brush)FindResource("Rose");
            BusStatus.Text = "✖ ViGEmBus غير مثبت (" + ex.Message + ") - ثبّته مرة واحدة من github.com/nefarius/ViGEmBus/releases";
            RefreshBtn.IsEnabled = false;
            foreach (var c in _c) c.Init(_c.ToList().IndexOf(c), Colors.Orange);
        }
        _ui.Tick += (_, _) => Update(); _ui.Start();
        Closed += (_, _) => _b?.Dispose();
    }

    void Update()
    {
        if (_b == null) return;
        for (int i = 0; i < _c.Length; i++)
        {
            var d = _b.Device(i);
            _c[i].Update(d != null, d?.Kind ?? "", d?.Battery ?? -1, d?.Charging ?? false);
        }
        WarnText.Visibility = _b.OpenFailed ? Visibility.Visible : Visibility.Collapsed;
    }

    async void Refresh_Click(object s, RoutedEventArgs e)
    {
        if (_b == null) return;
        RefreshBtn.IsEnabled = false; RefreshBtn.Content = "⏳  جاري التحديث...";
        await Task.Run(_b.Rescan);
        RefreshBtn.Content = "🔄  تحديث الدراعات"; RefreshBtn.IsEnabled = true; Update();
    }
}
