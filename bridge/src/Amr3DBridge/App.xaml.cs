using Amr3DBridge.Core;
namespace Amr3DBridge;
public partial class App : System.Windows.Application
{
    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

    protected override void OnExit(System.Windows.ExitEventArgs e) { try { timeEndPeriod(1); } catch { } base.OnExit(e); }

    void OnStart(object sender, System.Windows.StartupEventArgs e)
    {
        // نسخة مرفوعة الصلاحيات بتشتغل بدون نافذة لتثبيت/إزالة درايفر المايك الوهمي
        if (e.Args.Contains("--install-mic")) { Shutdown(MicDriver.Install()); return; }
        if (e.Args.Contains("--install-cable")) { Shutdown(MicDriver.InstallCable()); return; }
        if (e.Args.Contains("--remove-cable")) { Shutdown(MicDriver.RemoveCable()); return; }
        if (e.Args.Contains("--remove-mic")) { Shutdown(MicDriver.Remove()); return; }
        try { timeBeginPeriod(1); } catch { } // دقة مؤقتات ويندوز 1ms بدل ~15ms
        new MainWindow().Show();
    }
}
