using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace SmartNetSwitch;

/// <summary>
/// --install copies the program to Program Files (where only administrators can write) and
/// registers two scheduled tasks that run the worker elevated, so switching never asks for UAC.
/// Because the tasks run whatever sits at that path, the path must not be user-writable.
///
/// Each operation has two halves: the per-user half runs as the user (shortcut, startup entry,
/// settings) and the machine half runs elevated (program files, tasks). One UAC prompt each.
/// </summary>
public static class Installer
{
    public static bool RunningInstalled => string.Equals(Shell.Exe, Paths.InstalledExe, StringComparison.OrdinalIgnoreCase);

    // ---- per-user half ----
    public static int Install()
    {
        StopResident();

        string sid = WindowsIdentity.GetCurrent().User!.Value;
        int rc = Elevated($"--install-machine {sid}", () => InstallMachine(sid));
        if (rc != 0)
        {
            Message(rc == Cancelled ? T.InstallCancelled : T.InstallFailed(rc), MessageBoxIcon.Warning);
            Start(Shell.Exe);
            return rc;
        }

        Shell.CreateShortcuts(Paths.InstalledExe);
        Shell.SetStartup(Paths.InstalledExe);
        Start(Paths.InstalledExe);
        Message(T.Installed, MessageBoxIcon.Information);
        return 0;
    }

    public static int Uninstall()
    {
        if (MessageBox.Show(T.ConfirmUninstall, Paths.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return 1;

        StopResident();
        Shell.SetStartup(null);
        Shell.RemoveShortcuts();

        int rc = Elevated("--uninstall-machine", UninstallMachine);
        if (rc == Cancelled) { Message(T.UninstallCancelled, MessageBoxIcon.Warning); return rc; }

        try { Directory.Delete(Paths.Dir, recursive: true); } catch { }
        Message(T.Uninstalled, MessageBoxIcon.Information);
        return rc;
    }

    // ---- machine half (elevated) ----
    public static int InstallMachine(string sid)
    {
        try { sid = new SecurityIdentifier(sid).Value; }   // goes into the task XML: accept nothing but a SID
        catch { return 4; }

        try
        {
            Directory.CreateDirectory(Paths.InstallDir);
            if (!RunningInstalled && !Retry(() => File.Copy(Shell.Exe, Paths.InstalledExe, overwrite: true))) return 2;
        }
        catch { return 2; }

        foreach (var target in new[] { Link.Wifi, Link.Cable })
        {
            string xml = Path.Combine(Path.GetTempPath(), $"SmartNetSwitch-{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(xml, TaskXml(sid, target), Encoding.Unicode);
                if (Shell.Run("schtasks.exe", $"/create /tn \"{Shell.TaskName(target)}\" /xml \"{xml}\" /f") != 0) return 3;
            }
            catch { return 3; }
            finally { try { File.Delete(xml); } catch { } }
        }
        return 0;
    }

    public static int UninstallMachine()
    {
        foreach (var target in new[] { Link.Wifi, Link.Cable })
            Shell.Run("schtasks.exe", $"/delete /tn \"{Shell.TaskName(target)}\" /f");

        // Leave the network as Windows would have it.
        try { if (Net.Read().Wifi is { } wifi) Net.SetMetricBoth(wifi.Index, auto: true, 0); } catch { }

        if (!Directory.Exists(Paths.InstallDir)) return 0;
        if (!RunningInstalled)
        {
            try { Directory.Delete(Paths.InstallDir, recursive: true); } catch { return 5; }
            return 0;
        }

        // A program cannot delete its own folder while it runs: hand it to cmd, which keeps
        // trying for a minute, until this process and the one showing the final message are gone.
        string dir = Paths.InstallDir;
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe",
                $"/c \"for /l %i in (1,1,30) do @(if exist \"{dir}\" (rmdir /s /q \"{dir}\" 2>nul & ping -n 3 127.0.0.1 >nul))\"")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
        }
        catch { return 5; }
        return 0;
    }

    /// <summary>On demand only (no triggers), as the installing user, with the highest privileges that user has.</summary>
    static string TaskXml(string sid, Link target) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>SmartNetSwitch: switch the preferred network adapter to {target} without a UAC prompt.</Description>
          </RegistrationInfo>
          <Principals>
            <Principal id="Author">
              <UserId>{sid}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <ExecutionTimeLimit>PT2M</ExecutionTimeLimit>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{SecurityElement.Escape(Paths.InstalledExe)}</Command>
              <Arguments>--apply {target}</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

    // ---- helpers ----
    const int Cancelled = -1;

    /// <summary>Runs the machine half: inline when already elevated, otherwise in an elevated copy of this program.</summary>
    static int Elevated(string args, Func<int> inline)
    {
        if (Environment.IsPrivilegedProcess) return inline();
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Shell.Exe, args) { UseShellExecute = true, Verb = "runas" })!;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception) { return Cancelled; }   // UAC declined
    }

    /// <summary>Asks the resident app to exit and waits for it, so its .exe can be replaced.</summary>
    static void StopResident()
    {
        Shell.Send("quit", 500);
        for (int i = 0; i < 50; i++)
        {
            if (!Mutex.TryOpenExisting(Shell.MutexName, out var m)) return;
            m.Dispose();
            Thread.Sleep(100);
        }
    }

    static bool Retry(Action action)
    {
        for (int i = 0; ; i++)
        {
            try { action(); return true; }
            catch when (i < 10) { Thread.Sleep(300); }
            catch { return false; }
        }
    }

    static void Start(string exe)
    {
        // Its own folder as working directory, so it does not keep the installer's folder in use.
        try { Process.Start(new ProcessStartInfo(exe, "--tray") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) }); } catch { }
    }

    static void Message(string text, MessageBoxIcon icon) =>
        MessageBox.Show(text, Paths.AppName, MessageBoxButtons.OK, icon);
}
