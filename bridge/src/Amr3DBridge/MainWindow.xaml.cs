using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Amr3DBridge.Core;
namespace Amr3DBridge;

public partial class MainWindow : Window
{
    enum View { Start, Players, Mic }

    readonly NetHub _hub;
    readonly BridgeManager? _b;
    readonly PlayerCard[] _c;
    readonly DispatcherTimer _ui = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer _meter = new() { Interval = TimeSpan.FromMilliseconds(50) };
    View _view = View.Start;
    bool _micPrev, _phonePrev, _loading = true;

    public MainWindow()
    {
        InitializeComponent();
        _c = new[] { P0, P1, P2, P3 };
        _hub = new NetHub();
        try
        {
            _b = new BridgeManager(_hub.Wifi);
            BusStatus.Text = "✔ ViGEmBus يعمل - 4 دراعات افتراضية جاهزة   |   " + _hub.Info;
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
            BusStatus.Text = "⚠ ViGEmBus غير مثبت (" + ex.Message + ") - الدراعات محتاجاه (ثبّته مرة واحدة من github.com/nefarius/ViGEmBus/releases)، لكن المايك شغال بدونه   |   " + _hub.Info;
            for (int i = 0; i < _c.Length; i++) _c[i].Init(i, Colors.Orange);
        }
        InitMicPanel();
        _ui.Tick += (_, _) => Update(); _ui.Start();
        _meter.Tick += (_, _) => UpdateMic(); _meter.Start();
        Closed += (_, _) => { _b?.Dispose(); _hub.Dispose(); };
        SetView(View.Start);
    }

    // ------------------------------------------------------------ الشاشات

    void SetView(View v)
    {
        _view = v;
        StartView.Visibility = v == View.Start ? Visibility.Visible : Visibility.Collapsed;
        PlayersView.Visibility = v == View.Players ? Visibility.Visible : Visibility.Collapsed;
        MicView.Visibility = v == View.Mic ? Visibility.Visible : Visibility.Collapsed;
        HomeBtn.Visibility = v == View.Start ? Visibility.Collapsed : Visibility.Visible;
        RefreshBtn.Visibility = v == View.Players && _b != null ? Visibility.Visible : Visibility.Collapsed;
        WarnText.Visibility = Visibility.Collapsed;
        if (v == View.Mic) RefreshDevices();
    }

    void Home_Click(object s, RoutedEventArgs e) => SetView(View.Start);
    void RealPads_Click(object s, RoutedEventArgs e) => SetView(View.Players);

    void Update()
    {
        // الانتقال التلقائي أول ما الموبايل يبدأ دراع أو مايك (مرة لكل اتصال جديد)
        bool micNow = _hub.Mic.Active, phoneNow = _hub.Wifi?.HasPad == true;
        if (_view == View.Start && ((micNow && !_micPrev) || (phoneNow && !_phonePrev))) SetView(micNow ? View.Mic : View.Players);
        _micPrev = micNow; _phonePrev = phoneNow;

        if (_b == null) return;
        for (int i = 0; i < _c.Length; i++)
        {
            var d = _b.Device(i);
            _c[i].Update(d != null, d?.Kind ?? "", d?.Battery ?? -1, d?.Charging ?? false);
        }
        WarnText.Visibility = _view == View.Players && _b.OpenFailed ? Visibility.Visible : Visibility.Collapsed;
    }

    async void Refresh_Click(object s, RoutedEventArgs e)
    {
        if (_b == null) return;
        RefreshBtn.IsEnabled = false; RefreshBtn.Content = "⏳  جاري التحديث...";
        await Task.Run(_b.Rescan);
        RefreshBtn.Content = "🔄  تحديث الدراعات"; RefreshBtn.IsEnabled = true; Update();
    }

    // ------------------------------------------------------------ لوحة المايك

    void InitMicPanel()
    {
        NsCheck.IsChecked = _hub.Mic.Suppress;
        NsSlider.Value = _hub.Mic.Strength;
        NsValue.Text = _hub.Mic.Strength + "%";
        GainSlider.Value = _hub.Mic.GainDb;
        GainValue.Text = FmtDb(_hub.Mic.GainDb);
        EngineText.Text = "محرك العزل: " + _hub.Mic.Engine + (_hub.Mic.EngineNote != null ? " (" + _hub.Mic.EngineNote + ")" : "");
        RefreshDevices();
        _loading = false;
    }

    void RefreshDevices()
    {
        _loading = true;
        try
        {
            var devs = MicEngine.Devices();
            DevCombo.ItemsSource = devs;
            DevCombo.SelectedItem = devs.FirstOrDefault(d => d.Id == _hub.Mic.OutputId);
            bool virt = devs.Any(d => d.Name.Contains("CABLE", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Amr3D", StringComparison.OrdinalIgnoreCase));
            MicHint.Text = virt
                ? "في أي برنامج (ديسكورد، زووم، OBS…) اختار المايك الوهمي المقابل لجهاز الإخراج، مثلًا «CABLE Output» لو الإخراج «CABLE Input»."
                : "ما لقيتش جهاز صوت وهمي. من غيره الصوت هيطلع على سماعتك بس ومش هيظهر كمايك. ثبّت VB-Cable (تثبيت مؤقت مجاني) وارجع اضغط 🔄.";
        }
        catch (Exception ex) { MicHint.Text = "تعذر قراءة أجهزة الصوت: " + ex.Message; }
        _loading = false;
    }

    void UpdateMic()
    {
        if (_view != View.Mic) return;
        var m = _hub.Mic;
        InBar.Value = Math.Min(1, m.InLevel * 2); OutBar.Value = Math.Min(1, m.OutLevel * 2);
        string outp = m.OutputError != null ? "⚠ تعذر فتح جهاز الإخراج: " + m.OutputError
            : m.OutputName != null ? "الإخراج: " + m.OutputName : "⚠ اختار جهاز الإخراج";
        MicStatus.Text = (m.Active ? "🟢 بيستقبل صوت من الموبايل" : "⏳ في انتظار الموبايل… افتح Amr3D stick واختار المايك") + "   |   " + outp;
    }

    void Ns_Changed(object s, RoutedEventArgs e) { if (!_loading) _hub.Mic.Suppress = NsCheck.IsChecked == true; }

    static string FmtDb(int d) => (d > 0 ? "+" : "") + d + " dB";

    void Gain_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GainValue == null) return;
        GainValue.Text = FmtDb((int)GainSlider.Value);
        if (!_loading) _hub.Mic.GainDb = (int)GainSlider.Value;
    }

    void Ns_Changed2(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (NsValue == null) return;
        NsValue.Text = (int)NsSlider.Value + "%";
        if (!_loading) _hub.Mic.Strength = (int)NsSlider.Value;
    }

    void Dev_Changed(object s, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (DevCombo.SelectedItem is MicEngine.Dev d) _hub.Mic.SetOutput(d.Id);
    }

    void DevRefresh_Click(object s, RoutedEventArgs e) => RefreshDevices();
}
