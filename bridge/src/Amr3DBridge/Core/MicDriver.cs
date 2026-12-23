using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
namespace Amr3DBridge.Core;

/// <summary>
/// تثبيت/إزالة درايفر المايك الوهمي (Amr3D Mic Input ← Amr3D Microphone). ملفات الدرايفر جوه الـ exe (drv/*).
/// التثبيت بيتم في نسخة مرفوعة الصلاحيات من نفس الـ exe بوسيطة --install-mic أو --remove-mic.
/// النسخة التجريبية موقّعة بشهادة اختبار، فبتحتاج وضع الاختبار في ويندوز؛ النسخة النهائية الموقّعة من Microsoft (من غير ملف .cer) مش بتحتاجه.
/// </summary>
public static class MicDriver
{
    public const string HwId = @"ROOT\Amr3DVirtualMic";
    public const string Marker = "Amr3D Bridge Mic Input";
    public const int ExitRestart = 10;
    static readonly string LogPath = Path.Combine(Path.GetTempPath(), "amr3dmic-install.log");
    static readonly Guid MediaClass = new("4d36e96c-e325-11ce-bfc1-08002be10318");

    static readonly string[] Res = Assembly.GetExecutingAssembly().GetManifestResourceNames();
    public static bool HasOwnDriver => Res.Any(n => n.StartsWith("drv/"));
    public static bool HasCable => Res.Contains("vbcable.zip");
    public static bool HasPackage => HasOwnDriver || HasCable;
    public static bool CableInstalled() { try { return MicEngine.Devices().Any(d => d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase)); } catch { return false; } }

    public static bool Installed()
    {
        try { return MicEngine.Devices().Any(d => d.Name.Contains(Marker, StringComparison.OrdinalIgnoreCase)); }
        catch { return false; }
    }

    // ---- وضع الاختبار (قراءة من غير صلاحيات)
    [StructLayout(LayoutKind.Sequential)] struct SysCodeIntegrity { public uint Length; public uint Options; }
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, ref SysCodeIntegrity info, int len, out int ret);
    public static bool TestSigning
    {
        get
        {
            try
            {
                var i = new SysCodeIntegrity { Length = 8 };
                return NtQuerySystemInformation(103, ref i, 8, out _) == 0 && (i.Options & 0x2) != 0;
            }
            catch { return false; }
        }
    }

    /// <summary>يشغّل نفس الـ exe بصلاحيات المسؤول ويرجّع (كود الخروج، سجل الخطوات).</summary>
    public static (int code, string log) RunElevated(string arg)
    {
        try { File.Delete(LogPath); } catch { }
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!, arg) { UseShellExecute = true, Verb = "runas" };
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            string log = File.Exists(LogPath) ? File.ReadAllText(LogPath) : "";
            return (p.ExitCode, log);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return (-1, "اتلغت موافقة المسؤول (UAC)."); }
        catch (Exception ex) { return (-2, ex.Message); }
    }

    // ================= الجزء اللي بيشتغل مرفوع الصلاحيات =================
    static readonly StringBuilder Log = new();
    static void L(string s) => Log.AppendLine(s);
    static void Flush() { try { File.WriteAllText(LogPath, Log.ToString()); } catch { } }

    /// <summary>VB-CABLE (donationware من VB-Audio، موقّع من Microsoft): بنفك الحزمة ونشغّل برنامج التثبيت الرسمي، وإنت بتدوس Install Driver.</summary>
    public static int InstallCable() => RunCableSetup("تثبيت");
    public static int RemoveCable() => RunCableSetup("إزالة");

    static int RunCableSetup(string what)
    {
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "Amr3DVbCable");
            if (Directory.Exists(dir)) try { Directory.Delete(dir, true); } catch { }
            Directory.CreateDirectory(dir);
            using (var rs = Assembly.GetExecutingAssembly().GetManifestResourceStream("vbcable.zip") ?? throw new FileNotFoundException("حزمة VB-CABLE مش موجودة في النسخة دي من الجسر"))
                new System.IO.Compression.ZipArchive(rs).ExtractToDirectory(dir);
            bool arm = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == Architecture.Arm64;
            var setups = Directory.GetFiles(dir, "*Setup*.exe", SearchOption.AllDirectories);
            var exe = (arm ? setups.FirstOrDefault(f => f.Contains("arm", StringComparison.OrdinalIgnoreCase)) : null)
                      ?? setups.FirstOrDefault(f => f.Contains("x64", StringComparison.OrdinalIgnoreCase))
                      ?? setups.FirstOrDefault() ?? throw new FileNotFoundException("برنامج تثبيت VB-CABLE مش موجود جوه الحزمة");
            L($"{what}: بشغّل {Path.GetFileName(exe)} (اضغط Install Driver أو Remove Driver، وبعد كده ممكن تحتاج إعادة تشغيل).");
            using var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! })!;
            p.WaitForExit();
            Flush();
            return 0;
        }
        catch (Exception ex) { L("فشل: " + ex.Message); Flush(); return 1; }
    }

    public static int Install()
    {
        try
        {
            var dir = Extract();
            var cer = Path.Combine(dir, "amr3dmic-testcert.cer");
            bool testBuild = File.Exists(cer);
            if (testBuild && !TestSigning)
            {
                L("وضع الاختبار مقفول. هفعّله دلوقتي (محتاج إعادة تشغيل).");
                var (c, o) = Run("bcdedit", "/set testsigning on");
                L(o.Trim());
                Flush();
                return c == 0 ? ExitRestart : 1;
            }
            if (testBuild)
            {
                ImportCert(cer, StoreName.Root);
                ImportCert(cer, StoreName.TrustedPublisher);
                L("اتضافت شهادة الاختبار.");
            }
            var inf = Path.Combine(dir, "VirtualAudioDriver.inf");
            if (!File.Exists(inf)) throw new FileNotFoundException("ملف الدرايفر مش موجود جوه الجسر");
            InstallRoot(inf);
            L("تم تثبيت الدرايفر.");
            Flush();
            return 0;
        }
        catch (Exception ex) { L("فشل التثبيت: " + ex.Message); Flush(); return 1; }
    }

    public static int Remove()
    {
        try
        {
            int n = RemoveDevices();
            L($"اتشال {n} جهاز.");
            var (_, o) = Run("pnputil", "/enum-drivers");
            string? pub = null, last = null;
            foreach (var raw in o.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("Published Name", StringComparison.OrdinalIgnoreCase)) last = line[(line.IndexOf(':') + 1)..].Trim();
                else if (line.StartsWith("Original Name", StringComparison.OrdinalIgnoreCase) && line.Contains("VirtualAudioDriver", StringComparison.OrdinalIgnoreCase)) pub = last;
            }
            if (pub != null) { var (_, r) = Run("pnputil", $"/delete-driver {pub} /uninstall /force"); L(r.Trim()); }
            Flush();
            return 0;
        }
        catch (Exception ex) { L("فشلت الإزالة: " + ex.Message); Flush(); return 1; }
    }

    static string Extract()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Amr3DMicDrv");
        if (Directory.Exists(dir)) try { Directory.Delete(dir, true); } catch { }
        Directory.CreateDirectory(dir);
        var asm = Assembly.GetExecutingAssembly();
        foreach (var n in asm.GetManifestResourceNames().Where(n => n.StartsWith("drv/")))
        {
            using var rs = asm.GetManifestResourceStream(n)!;
            using var fs = File.Create(Path.Combine(dir, n[4..]));
            rs.CopyTo(fs);
        }
        return dir;
    }

    static (int code, string output) Run(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o);
    }

    static void ImportCert(string path, StoreName store)
    {
        using var st = new X509Store(store, StoreLocation.LocalMachine);
        st.Open(OpenFlags.ReadWrite);
        st.Add(new X509Certificate2(path));
    }

    // ---- SetupAPI (نفس طريقة devcon install)
    [StructLayout(LayoutKind.Sequential)]
    struct DevInfoData { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetINFClassW(string inf, ref Guid g, StringBuilder name, int size, out int req);
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid g, IntPtr hwnd);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string name, ref Guid g, string? desc, IntPtr hwnd, int flags, ref DevInfoData d);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref DevInfoData d, int prop, byte[] buf, int size);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiCallClassInstaller(int fn, IntPtr set, ref DevInfoData d);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid g, string? enumerator, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref DevInfoData d);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref DevInfoData d, int prop, out int type, byte[] buf, int size, out int req);
    [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hwid, string inf, int flags, out bool reboot);

    const int SPDRP_HARDWAREID = 1, DICD_GENERATE_ID = 1, DIF_REGISTERDEVICE = 0x19, DIF_REMOVE = 5, DIGCF_PRESENT = 2, INSTALLFLAG_FORCE = 1;

    static void InstallRoot(string inf)
    {
        var cls = Guid.Empty;
        var name = new StringBuilder(64);
        if (!SetupDiGetINFClassW(inf, ref cls, name, name.Capacity, out _)) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetINFClass");
        var set = SetupDiCreateDeviceInfoList(ref cls, IntPtr.Zero);
        if (set == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCreateDeviceInfoList");
        try
        {
            var d = new DevInfoData { cbSize = Marshal.SizeOf<DevInfoData>() };
            if (!SetupDiCreateDeviceInfoW(set, name.ToString(), ref cls, null, IntPtr.Zero, DICD_GENERATE_ID, ref d)) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCreateDeviceInfo");
            var hw = Encoding.Unicode.GetBytes(HwId + "\0\0");
            if (!SetupDiSetDeviceRegistryPropertyW(set, ref d, SPDRP_HARDWAREID, hw, hw.Length)) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiSetDeviceRegistryProperty");
            if (!SetupDiCallClassInstaller(DIF_REGISTERDEVICE, set, ref d)) throw new Win32Exception(Marshal.GetLastWin32Error(), "DIF_REGISTERDEVICE");
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, HwId, inf, INSTALLFLAG_FORCE, out bool reboot))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateDriverForPlugAndPlayDevices");
        if (reboot) L("ويندوز طلب إعادة تشغيل لإكمال التثبيت.");
    }

    static int RemoveDevices()
    {
        var cls = MediaClass;
        var set = SetupDiGetClassDevsW(ref cls, "ROOT", IntPtr.Zero, DIGCF_PRESENT);
        if (set == new IntPtr(-1)) return 0;
        int removed = 0;
        try
        {
            var buf = new byte[1024];
            for (int i = 0; ; i++)
            {
                var d = new DevInfoData { cbSize = Marshal.SizeOf<DevInfoData>() };
                if (!SetupDiEnumDeviceInfo(set, i, ref d)) break;
                if (!SetupDiGetDeviceRegistryPropertyW(set, ref d, SPDRP_HARDWAREID, out _, buf, buf.Length, out int req)) continue;
                var ids = Encoding.Unicode.GetString(buf, 0, Math.Min(req, buf.Length)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (ids.Any(x => x.Equals(HwId, StringComparison.OrdinalIgnoreCase)) && SetupDiCallClassInstaller(DIF_REMOVE, set, ref d)) removed++;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return removed;
    }
}
