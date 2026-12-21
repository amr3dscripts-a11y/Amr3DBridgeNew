using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
namespace Amr3DBridge.Core;

/// <summary>
/// عزل ضوضاء بالذكاء الاصطناعي (RNNoise من Xiph/Mozilla). الـ DLL بتتبني وقت الـ Build وبتتحط جوه الـ exe،
/// فبتتفك تلقائيًا في %LocalAppData%\Amr3DBridge\native ومفيش تثبيت ولا إنترنت. لو فشل التحميل بنرجع للعازل المدمج.
/// </summary>
public sealed class RnnoiseDenoiser : IDisposable
{
    public const int Frame = 480; // 10ms @ 48kHz

    delegate IntPtr CreateFn(IntPtr model);
    delegate void DestroyFn(IntPtr st);
    delegate float ProcessFn(IntPtr st, IntPtr outp, IntPtr inp);

    static readonly object Gate = new();
    static bool _tried;
    static CreateFn? _create;
    static DestroyFn? _destroy;
    static ProcessFn? _process;
    public static string? LoadError { get; private set; }

    public static bool Available { get { Load(); return _create != null; } }

    static void Load()
    {
        lock (Gate)
        {
            if (_tried) return;
            _tried = true;
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using var rs = asm.GetManifestResourceStream("rnnoise.dll");
                if (rs == null) { LoadError = "النسخة دي من الجسر مفيهاش RNNoise"; return; }
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Amr3DBridge", "native");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, $"rnnoise-{rs.Length}.dll");
                if (!File.Exists(path) || new FileInfo(path).Length != rs.Length)
                {
                    var tmp = path + "." + Environment.ProcessId + ".tmp";
                    using (var fs = File.Create(tmp)) rs.CopyTo(fs);
                    try { File.Move(tmp, path, true); } catch { try { File.Delete(tmp); } catch { } }
                }
                var lib = NativeLibrary.Load(path);
                _create = Marshal.GetDelegateForFunctionPointer<CreateFn>(NativeLibrary.GetExport(lib, "rnnoise_create"));
                _destroy = Marshal.GetDelegateForFunctionPointer<DestroyFn>(NativeLibrary.GetExport(lib, "rnnoise_destroy"));
                _process = Marshal.GetDelegateForFunctionPointer<ProcessFn>(NativeLibrary.GetExport(lib, "rnnoise_process_frame"));
            }
            catch (Exception ex) { LoadError = ex.Message; _create = null; }
        }
    }

    IntPtr _st, _in, _out;
    readonly float[] _tmp = new float[Frame];
    public float Vad { get; private set; }

    public RnnoiseDenoiser()
    {
        if (!Available) throw new InvalidOperationException(LoadError ?? "RNNoise unavailable");
        _st = _create!(IntPtr.Zero);
        if (_st == IntPtr.Zero) throw new InvalidOperationException("rnnoise_create failed");
        _in = Marshal.AllocHGlobal(Frame * 4);
        _out = Marshal.AllocHGlobal(Frame * 4);
    }

    /// <summary>480 عيّنة float (-1..1) → 480 عيّنة معزولة.</summary>
    public void Process(float[] input, float[] output)
    {
        for (int i = 0; i < Frame; i++) _tmp[i] = input[i] * 32768f; // RNNoise بيتوقع مقياس int16
        Marshal.Copy(_tmp, 0, _in, Frame);
        Vad = _process!(_st, _out, _in);
        Marshal.Copy(_out, _tmp, 0, Frame);
        for (int i = 0; i < Frame; i++) output[i] = _tmp[i] / 32768f;
    }

    public void Dispose()
    {
        if (_st != IntPtr.Zero) { _destroy?.Invoke(_st); _st = IntPtr.Zero; }
        if (_in != IntPtr.Zero) { Marshal.FreeHGlobal(_in); _in = IntPtr.Zero; }
        if (_out != IntPtr.Zero) { Marshal.FreeHGlobal(_out); _out = IntPtr.Zero; }
    }
}
