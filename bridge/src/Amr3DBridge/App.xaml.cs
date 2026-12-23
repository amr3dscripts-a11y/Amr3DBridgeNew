using Amr3DBridge.Core;
namespace Amr3DBridge;
public partial class App : System.Windows.Application
{
    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

    static System.Threading.Mutex? _single;

    protected override void OnExit(System.Windows.ExitEventArgs e) { try { timeEndPeriod(1); } catch { } base.OnExit(e); }

    void OnStart(object sender, System.Windows.StartupEventArgs e)
    {
        // نسخة مرفوعة الصلاحيات بتشتغل بدون نافذة لتثبيت/إزالة درايفر المايك الوهمي
        if (e.Args.Contains("--install-mic")) { Shutdown(MicDriver.Install()); return; }
        if (e.Args.Contains("--install-cable")) { Shutdown(MicDriver.InstallCable()); return; }
        if (e.Args.Contains("--remove-cable")) { Shutdown(MicDriver.RemoveCable()); return; }
        if (e.Args.Contains("--remove-mic")) { Shutdown(MicDriver.Remove()); return; }
        // نسخة واحدة بس: لو فيه جسر تاني شغال (حتى مخفي في Task Manager) كل واحد بيعمل 4 دراعات Xbox افتراضية
        // وبيفتح نفس الدراع، فاللعبة بتشوف دراعات مكررة وبتقرأ الضغطة مرتين.
        _single = new System.Threading.Mutex(true, "Local\\Amr3DBridge.Single", out bool first);
        if (!first)
        {
            System.Windows.MessageBox.Show("الجسر شغال بالفعل. اقفله من Task Manager (Amr3DBridge) لو مش شايفه، وبعدها افتحه تاني.", "Amr3D Bridge");
            Shutdown();
            return;
        }
        try { timeBeginPeriod(1); } catch { } // دقة مؤقتات ويندوز 1ms بدل ~15ms
        new MainWindow().Show();
    }
}
