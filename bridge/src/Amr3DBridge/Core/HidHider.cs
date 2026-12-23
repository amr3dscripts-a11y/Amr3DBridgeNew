using System.Diagnostics;
using System.IO;
namespace Amr3DBridge.Core;

/// <summary>
/// بيمنع القراءة المزدوجة: الدراع الأصلي (PS4 أو موبايل بلوتوث) بيظهر للألعاب مع الـ Xbox 360 الافتراضي.
/// لو HidHide (من Nefarius) مثبّت، بنخفي الدراع الأصلي عن كل البرامج ما عدا الجسر.
/// </summary>
public static class HidHider
{
    static readonly string Cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "Nefarius Software Solutions", "HidHide", "x64", "HidHideCLI.exe");
    static readonly string StatePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Amr3DBridge", "hidden.txt");
    static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase);
    static bool _init, _cloaked;

    public static bool Available => File.Exists(Cli);
    public static int HiddenCount => Hidden.Count;
    public static string? LastError { get; private set; }

    /// <summary>مسار HID (\\?\hid#vid_054c&pid_09cc#7&...#{guid}) ← مسار الجهاز (HID\VID_054C&PID_09CC\7&...).</summary>
    public static string? InstanceOf(string devicePath)
    {
        try
        {
            var p = devicePath;
            if (p.StartsWith(@"\\?\")) p = p[4..];
            int g = p.LastIndexOf("#{", StringComparison.Ordinal);
            if (g > 0) p = p[..g];
            p = p.Replace('#', '\\').ToUpperInvariant();
            return p.StartsWith("HID\\") ? p : null;
        }
        catch { return null; }
    }

    static int Run(string args)
    {
        try
        {
            var psi = new ProcessStartInfo(Cli, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return -1; }
            if (p.ExitCode != 0) LastError = (args + " → " + o.Trim()).Trim();
            return p.ExitCode;
        }
        catch (Exception ex) { LastError = ex.Message; return -1; }
    }

    static void Init()
    {
        if (_init) return;
        _init = true;
        // لو الجسر اتقفل فجأة قبل كده وساب أجهزة مخفية: نظهرها
        try
        {
            if (File.Exists(StatePath))
                foreach (var l in File.ReadAllLines(StatePath).Where(x => x.Length > 0)) Run($"--dev-unhide \"{l}\"");
        }
        catch { }
        Run($"--app-reg \"{Environment.ProcessPath}\""); // الجسر نفسه لازم يفضل شايف الدراع
    }

    static void SaveState()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllLines(StatePath, Hidden);
        }
        catch { }
    }

    /// <summary>يخلّي المخفي = المطلوب بالظبط.</summary>
    static readonly object Gate = new();
    public static void Sync(ICollection<string> wanted)
    {
        lock (Gate) SyncLocked(wanted);
    }

    static void SyncLocked(ICollection<string> wanted)
    {
        if (!Available) return;
        if (wanted.Count == 0 && Hidden.Count == 0) return;
        Init();
        foreach (var w in wanted.Where(w => !Hidden.Contains(w)).ToList())
            if (Run($"--dev-hide \"{w}\"") == 0) Hidden.Add(w);
        foreach (var h in Hidden.Where(h => !wanted.Contains(h)).ToList())
        {
            Run($"--dev-unhide \"{h}\"");
            Hidden.Remove(h);
        }
        if (Hidden.Count > 0 && !_cloaked) { if (Run("--cloak-on") == 0) _cloaked = true; }
        else if (Hidden.Count == 0 && _cloaked) { Run("--cloak-off"); _cloaked = false; }
        SaveState();
    }

    public static void ReleaseAll() => Sync(new List<string>());
}
