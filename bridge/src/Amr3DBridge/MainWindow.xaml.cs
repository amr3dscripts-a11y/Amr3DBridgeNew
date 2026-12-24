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
        if (_hub.Web != null)
        {
            QrUrl.Text = _hub.WebUrl;
            try { QrImg.Source = QrMaker.Make(_hub.WebUrl); QrPanel.Visibility = Visibility.Visible; } catch { }
        }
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
        RefreshHide();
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
        LoadEqUi();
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
            bool own = devs.Any(d => d.Name.Contains(MicDriver.Marker, StringComparison.OrdinalIgnoreCase));
            bool cable = devs.Any(d => d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));
            bool outVirtual = _hub.Mic.OutputName != null && (_hub.Mic.OutputName.Contains(MicDriver.Marker, StringComparison.OrdinalIgnoreCase) || _hub.Mic.OutputName.Contains("CABLE", StringComparison.OrdinalIgnoreCase));
            MicHint.Text = own
                ? "في أي برنامج تسجيل أو ديسكورد أو زووم اختار المايك «Amr3D Bridge Microphone». جهاز الإخراج هنا لازم يكون «Amr3D Bridge Mic Input»."
                : cable ? "في أي برنامج اختار «CABLE Output» كمايك. جهاز الإخراج هنا لازم يكون «CABLE Input»."
                : "ما فيش جهاز صوت وهمي. من غيره الصوت هيطلع على سماعتك بس ومش هيظهر كمايك. اضغط «تثبيت المايك الوهمي».";
            if ((own || cable) && !outVirtual) MicHint.Text += "\n⚠ جهاز الإخراج الحالي مش وهمي، فالصوت هيطلع من السماعات.";
            bool useCable = !MicDriver.HasOwnDriver && MicDriver.HasCable;
            bool have = own || (useCable && cable);
            DrvStatus.Text = have ? "✓ متثبّت" : MicDriver.HasPackage ? "غير متثبّت" + (useCable || MicDriver.TestSigning ? "" : " (النسخة التجريبية محتاجة وضع الاختبار وإعادة تشغيل)") : "حزمة المايك الوهمي مش موجودة في النسخة دي";
            DrvInstallBtn.IsEnabled = !have && MicDriver.HasPackage; DrvRemoveBtn.IsEnabled = have;
            CreditText.Visibility = useCable ? Visibility.Visible : Visibility.Collapsed;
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

    static readonly int[][] EqPresets = { new[] { -2, -6, 6, 4 }, new[] { 0, -3, 4, 4 }, new[] { 2, -1, 3, 2 }, new[] { 0, 0, 0, 0 } };
    void LoadEqUi()
    {
        EqChk.IsChecked = _hub.Mic.EqOn;
        EqBass.Value = _hub.Mic.EqBass; EqWarm.Value = _hub.Mic.EqWarm; EqClar.Value = _hub.Mic.EqClarity; EqAir.Value = _hub.Mic.EqAir;
        ShowEqValues();
    }
    void ShowEqValues() { EqBassV.Text = FmtDb((int)EqBass.Value); EqWarmV.Text = FmtDb((int)EqWarm.Value); EqClarV.Text = FmtDb((int)EqClar.Value); EqAirV.Text = FmtDb((int)EqAir.Value); }
    void ApplyEq() { if (_loading) return; _hub.Mic.SetEq(EqChk.IsChecked == true, (int)EqBass.Value, (int)EqWarm.Value, (int)EqClar.Value, (int)EqAir.Value); }
    void Eq_Changed(object s, RoutedEventArgs e) => ApplyEq();
    void Eq_Changed2(object s, RoutedPropertyChangedEventArgs<double> e) { if (EqAirV == null) return; ShowEqValues(); ApplyEq(); }
    void EqPreset_Changed(object s, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || EqPreset.SelectedIndex < 0) return;
        var p = EqPresets[EqPreset.SelectedIndex];
        _loading = true; EqBass.Value = p[0]; EqWarm.Value = p[1]; EqClar.Value = p[2]; EqAir.Value = p[3]; _loading = false;
        ShowEqValues(); ApplyEq();
    }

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

    bool _hideLoading;
    void RefreshHide()
    {
        if (_b == null) { HidePanel.Visibility = Visibility.Collapsed; return; }
        _hideLoading = true; HideChk.IsChecked = _b.HideOriginal; _hideLoading = false;
        bool ok = HidHider.Available;
        HideChk.IsEnabled = ok;
        HideDl.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        HideText.Text = !ok ? "من غير HidHide الألعاب بتشوف الدراع الأصلي (PS4 أو موبايل بلوتوث) مع الـ Xbox 360 الافتراضي فبيتقرأ مرتين. ثبّت HidHide مرة واحدة (بعدها أعد تشغيل الكمبيوتر) وارجع هنا. دراع الواي فاي مش محتاجه."
            : HidHider.HiddenCount > 0 ? $"شغال: {HidHider.HiddenCount} دراع أصلي مخفي عن الألعاب والجسر لسه شايفه."
            : "جاهز. أي دراع أصلي في وضع التحويل هيتخفي لوحده. (دراع الواي فاي مش بيحتاج إخفاء)" + (HidHider.LastError != null ? "\nآخر خطأ: " + HidHider.LastError : "");
    }
    void Hide_Changed(object s, RoutedEventArgs e) { if (_hideLoading || _b == null) return; _b.HideOriginal = HideChk.IsChecked == true; }
    void HideDl_Click(object s, RoutedEventArgs e) { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/nefarius/HidHide/releases") { UseShellExecute = true }); } catch { } }

    async void DrvInstall_Click(object s, RoutedEventArgs e)
    {
        DrvInstallBtn.IsEnabled = DrvRemoveBtn.IsEnabled = false; DrvStatus.Text = "جارٍ التثبيت… وافق على رسالة المسؤول";
        var (code, log) = await Task.Run(() => MicDriver.RunElevated(!MicDriver.HasOwnDriver && MicDriver.HasCable ? "--install-cable" : "--install-mic"));
        if (code == MicDriver.ExitRestart)
            MessageBox.Show("اتفعّل وضع الاختبار في ويندوز (النسخة التجريبية من الدرايفر محتاجاه).\nأعد تشغيل الكمبيوتر، وبعدها افتح الجسر واضغط «تثبيت المايك الوهمي» تاني.", "Amr3D Bridge");
        else if (code != 0) MessageBox.Show("ما اتثبّتش.\n" + log, "Amr3D Bridge");
        else { await Task.Delay(2500); if (!MicDriver.HasOwnDriver) MessageBox.Show("لو برنامج VB-CABLE طلب إعادة تشغيل، أعد تشغيل الكمبيوتر وبعدها افتح الجسر.", "Amr3D Bridge"); }
        PickOwnOutput();
        RefreshDevices();
    }

    async void DrvRemove_Click(object s, RoutedEventArgs e)
    {
        DrvInstallBtn.IsEnabled = DrvRemoveBtn.IsEnabled = false; DrvStatus.Text = "جارٍ الإزالة…";
        var (code, log) = await Task.Run(() => MicDriver.RunElevated(!MicDriver.HasOwnDriver && MicDriver.HasCable ? "--remove-cable" : "--remove-mic"));
        if (code != 0) MessageBox.Show("ما اتشالش.\n" + log, "Amr3D Bridge");
        await Task.Delay(1500);
        RefreshDevices();
    }

    void PickOwnOutput()
    {
        try
        {
            var d = MicEngine.Devices().FirstOrDefault(x => x.Name.Contains(MicDriver.Marker, StringComparison.OrdinalIgnoreCase))
                    ?? MicEngine.Devices().FirstOrDefault(x => x.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));
            if (d != null) _hub.Mic.SetOutput(d.Id);
        }
        catch { }
    }
}
