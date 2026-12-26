using System.Runtime.InteropServices;

namespace Hajimi;

// Avalonia loads AppKit before these UI-thread callbacks run. Access only
// frontmost application metadata, never screen contents or window titles.
internal static class NativePlatform
{
    internal const string DisplayName = "macOS";
    private const int MaxVoices = 12;
    private static readonly List<(string Path, nint Sound)> Voices = new();

    internal static bool? IsHostForeground()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            if (pthread_main_np() == 0) return null;
            using var pool = new Pool();
            nint workspace = Send(objc_getClass("NSWorkspace"), Sel.SharedWorkspace);
            nint app = Send(workspace, Sel.FrontmostApplication);
            if (app == 0) return null;
            // The widget's own menu or game may temporarily receive focus.
            if (GetPid(app, Sel.ProcessIdentifier) == Environment.ProcessId) return true;
            string id = ReadString(app, Sel.BundleIdentifier);
            if (string.IsNullOrWhiteSpace(id)) return null;
            if (id.Equals("com.google.antigravity", StringComparison.OrdinalIgnoreCase)) return true;
            // Allow a renamed bundle identifier without matching the separate IDE.
            string name = ReadString(app, Sel.LocalizedName);
            return string.IsNullOrWhiteSpace(name) ? null :
                name.Equals("Antigravity", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    private static string ReadString(nint obj, nint selector) =>
        Marshal.PtrToStringUTF8(Send(Send(obj, selector), Sel.Utf8));

    internal static void Play(string wavPath)
    {
        if (!OperatingSystem.IsMacOS() || !File.Exists(wavPath)) return;
        try
        {
            if (pthread_main_np() == 0) return;
            using var pool = new Pool();
            // NSSound.play is asynchronous. Reuse only idle voices, and never
            // interrupt a playing sound to make room for another click.
            int idle = -1;
            for (int i = 0; i < Voices.Count; i++)
            {
                var voice = Voices[i];
                if (GetBool(voice.Sound, Sel.IsPlaying) != 0) continue;
                if (voice.Path == wavPath)
                {
                    SetTime(voice.Sound, Sel.SetCurrentTime, 0);
                    GetBool(voice.Sound, Sel.Play);
                    return;
                }
                idle = i;
            }
            if (Voices.Count >= MaxVoices)
            {
                if (idle < 0) return;
                SendVoid(Voices[idle].Sound, Sel.Release);
                Voices.RemoveAt(idle);
            }
            nint path = FromUtf8(objc_getClass("NSString"), Sel.StringWithUtf8, wavPath);
            if (path == 0) return;
            nint sound = InitSound(Send(objc_getClass("NSSound"), Sel.Alloc), Sel.InitFile, path, 0);
            if (sound == 0) return;
            SetVolume(sound, Sel.SetVolume, 0.38f);
            if (GetBool(sound, Sel.Play) != 0) Voices.Add((wavPath, sound));
            else SendVoid(sound, Sel.Release);
        }
        catch (Exception ex) when (Unavailable(ex)) { }
    }

    private static bool Unavailable(Exception ex) =>
        ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException;

    private sealed class Pool : IDisposable
    {
        private readonly nint pool = Send(objc_getClass("NSAutoreleasePool"), Sel.New);
        public void Dispose() => SendVoid(pool, Sel.Drain);
    }

    private static class Sel
    {
        internal static readonly nint New = sel_registerName("new"), Drain = sel_registerName("drain"),
            SharedWorkspace = sel_registerName("sharedWorkspace"), FrontmostApplication = sel_registerName("frontmostApplication"),
            ProcessIdentifier = sel_registerName("processIdentifier"), BundleIdentifier = sel_registerName("bundleIdentifier"),
            LocalizedName = sel_registerName("localizedName"), Utf8 = sel_registerName("UTF8String"),
            IsPlaying = sel_registerName("isPlaying"), Play = sel_registerName("play"),
            Release = sel_registerName("release"), Alloc = sel_registerName("alloc"),
            SetCurrentTime = sel_registerName("setCurrentTime:"), SetVolume = sel_registerName("setVolume:"),
            StringWithUtf8 = sel_registerName("stringWithUTF8String:"),
            InitFile = sel_registerName("initWithContentsOfFile:byReference:");
    }

    // Each objc_msgSend signature must match the native return and argument
    // types, especially floating-point arguments on Apple silicon.
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern int pthread_main_np();
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendVoid(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern int GetPid(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte GetBool(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetTime(nint obj, nint sel, double value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetVolume(nint obj, nint sel, float value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint InitSound(nint obj, nint sel, nint path, byte byReference);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint FromUtf8(nint obj, nint sel, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
}
