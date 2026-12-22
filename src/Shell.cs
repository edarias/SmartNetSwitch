using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;

namespace SmartNetSwitch;

/// <summary>What touches the desktop: shortcuts, taskbar, startup, and the channel between instances.</summary>
public static class Shell
{
    /// <summary>The AppUserModelID carried by the shortcut, so a pinned shortcut and the app are one taskbar button.</summary>
    public const string AppId = "SmartNetSwitch.App";
    public const string MutexName = @"Local\SmartNetSwitch.Resident";
    const string LinkName = "SmartNetSwitch.lnk";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "SmartNetSwitch";

    public static string Exe => Environment.ProcessPath!;

    /// <summary>The scheduled task that applies a target elevated, without a UAC prompt. Created by --install.</summary>
    public static string TaskName(Link target) => $"SmartNetSwitch {target}";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    public static void SetAppId() => SetCurrentProcessExplicitAppUserModelID(AppId);

    // ---- shortcuts ----
    static string StartMenu => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), LinkName);

    /// <summary>Start menu first, then the copies the user may have made: desktop and taskbar pin.</summary>
    static IEnumerable<string> ShortcutPlaces()
    {
        yield return StartMenu;
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), LinkName);
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar", LinkName);
    }

    static dynamic WScriptShell() => Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;

    /// <summary>Creates the Start menu shortcut and re-targets any existing copy to <paramref name="exe"/>.</summary>
    public static void CreateShortcuts(string exe)
    {
        Icons.EnsureIcoFiles();
        dynamic shell = WScriptShell();
        foreach (string lnk in ShortcutPlaces())
        {
            if (lnk != StartMenu && !File.Exists(lnk)) continue;
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = exe;
            sc.Arguments = "";
            sc.WorkingDirectory = Path.GetDirectoryName(exe);
            sc.IconLocation = Icons.IcoPath(Link.None) + ",0";   // the resident app repaints it with the real state
            sc.Description = T.ShortcutAbout;
            sc.Save();
            LnkAppId.Set(lnk, AppId);
        }
    }

    public static void RemoveShortcuts()
    {
        foreach (string lnk in ShortcutPlaces())
            try { File.Delete(lnk); } catch { }
    }

    /// <summary>
    /// Paints the shortcuts with the given icon and description.
    /// The taskbar only repaints a pinned icon when the .lnk is rewritten and SHCNE_ASSOCCHANGED
    /// arrives RIGHT after it (30-75 ms on Windows 11 build 26300). The notification alone,
    /// or the rewrite alone, is not enough.
    /// </summary>
    public static void SyncShortcuts(string iconFile, string description)
    {
        try
        {
            dynamic? shell = null;
            string wantIcon = iconFile + ",0";
            bool changed = false;
            foreach (string lnk in ShortcutPlaces().Where(File.Exists))
            {
                shell ??= WScriptShell();
                dynamic sc = shell.CreateShortcut(lnk);
                if (string.Equals((string)sc.IconLocation, wantIcon, StringComparison.OrdinalIgnoreCase)
                    && (string)sc.Description == description) continue;
                sc.IconLocation = wantIcon;
                sc.Description = description;
                sc.Save();   // keeps the AppUserModelID already stored in the .lnk
                changed = true;
            }
            if (changed)
                SHChangeNotify(0x08000000 /*SHCNE_ASSOCCHANGED*/, 0x1000 /*SHCNF_FLUSH*/, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex) { Log.Write("SyncShortcuts: " + ex.Message); }
    }

    // ---- start with Windows (HKCU, no administrator needed) ----
    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string;
        }
        set => SetStartup(value ? Exe : null);
    }

    public static void SetStartup(string? exe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (exe is not null) key.SetValue(RunName, $"\"{exe}\" --tray"); else key.DeleteValue(RunName, false);
    }

    // ---- run the change with privileges, without a window ----
    public static bool Elevate(Link target)
    {
        if (Environment.IsPrivilegedProcess) { Worker.Apply(target, false); return true; }

        // Installed: a scheduled task runs the worker elevated, no UAC prompt.
        if (Run("schtasks.exe", $"/run /tn \"{TaskName(target)}\"") == 0) return true;

        // Not installed: ask through UAC every time.
        try
        {
            Process.Start(new ProcessStartInfo(Exe, $"--apply {target}") { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch { return false; }   // UAC cancelled
    }

    public static int Run(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true })!;
            p.WaitForExit(15000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch { return -1; }
    }

    // ---- channel between instances: one line per message, same user only ----
    //   toggle | wifi | cable | quit      from a second instance (a click on the shortcut)
    //   result {json}                     from the elevated worker
    const string PipeName = "SmartNetSwitch.Command";

    public static bool Send(string line, int timeoutMs = 2000)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(timeoutMs);
            using var w = new StreamWriter(pipe);
            w.WriteLine(line);
            return true;
        }
        catch { return false; }
    }

    public static void Listen(Action<string> onLine)
    {
        new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    pipe.WaitForConnection();
                    using var r = new StreamReader(pipe);
                    if (r.ReadLine() is { Length: > 0 } line) onLine(line.Trim());
                }
                catch (Exception ex) { Log.Write("Pipe: " + ex.Message); Thread.Sleep(1000); }
            }
        }) { IsBackground = true, Name = "SmartNetSwitch pipe" }.Start();
    }
}

/// <summary>Writes System.AppUserModel.ID into a .lnk, which WScript.Shell cannot do.</summary>
static class LnkAppId
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class CShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PROPERTYKEY key);
        void GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        void SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointer;
    }

    static PROPERTYKEY Key() => new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };

    public static void Set(string lnkPath, string appId)
    {
        object link = new CShellLink();
        var key = Key();
        var value = new PROPVARIANT { vt = 31 /*VT_LPWSTR*/, pointer = Marshal.StringToCoTaskMemUni(appId) };
        try
        {
            ((IPersistFile)link).Load(lnkPath, 2 /*STGM_READWRITE*/);
            var store = (IPropertyStore)link;
            store.SetValue(ref key, ref value);
            store.Commit();
            ((IPersistFile)link).Save(lnkPath, true);
        }
        finally { Marshal.FreeCoTaskMem(value.pointer); Marshal.ReleaseComObject(link); }
    }

    public static string? Get(string lnkPath)
    {
        object link = new CShellLink();
        var key = Key();
        try
        {
            ((IPersistFile)link).Load(lnkPath, 0 /*STGM_READ*/);
            ((IPropertyStore)link).GetValue(ref key, out var value);
            return value.vt == 31 ? Marshal.PtrToStringUni(value.pointer) : null;
        }
        finally { Marshal.ReleaseComObject(link); }
    }
}

public static class Log
{
    static readonly object Gate = new();
    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Paths.Ensure();
                if (File.Exists(Paths.LogFile) && new FileInfo(Paths.LogFile).Length > 200_000) File.Delete(Paths.LogFile);
                File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
