using Amr3DBridge.Core;
namespace Amr3DBridge;
public partial class App : System.Windows.Application
{
    void OnStart(object sender, System.Windows.StartupEventArgs e)
    {
        // نسخة مرفوعة الصلاحيات بتشتغل بدون نافذة لتثبيت/إزالة درايفر المايك الوهمي
        if (e.Args.Contains("--install-mic")) { Shutdown(MicDriver.Install()); return; }
        if (e.Args.Contains("--install-cable")) { Shutdown(MicDriver.InstallCable()); return; }
        if (e.Args.Contains("--remove-cable")) { Shutdown(MicDriver.RemoveCable()); return; }
        if (e.Args.Contains("--remove-mic")) { Shutdown(MicDriver.Remove()); return; }
        new MainWindow().Show();
    }
}
