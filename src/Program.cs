namespace SmartNetSwitch;

/// <summary>
/// SmartNetSwitch.exe              toggles (when one is already resident) or stays resident
/// SmartNetSwitch.exe wifi|cable   asks for that adapter
/// SmartNetSwitch.exe --tray       resident, changes nothing (start with Windows)
/// SmartNetSwitch.exe --status     prints what the network says now (use with | Out-String)
/// SmartNetSwitch.exe --install    copies itself to Program Files, adds the shortcut and the no-UAC tasks
/// SmartNetSwitch.exe --uninstall  removes all of it
/// SmartNetSwitch.exe --apply Wifi|Cable [--keep]   the change itself; needs administrator
/// </summary>
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        T.Use(Config.Load().Language);

        string cmd = args.Length > 0 ? args[0].TrimStart('-', '/').ToLowerInvariant() : "";
        switch (cmd)
        {
            case "apply":
                Enum.TryParse<Link>(args.ElementAtOrDefault(1), ignoreCase: true, out var target);
                return Worker.Apply(target, args.Contains("--keep"));
            case "status":
                Console.WriteLine(Net.Read().Describe());
                var cfg = Config.Load();
                Console.WriteLine($"Preference: {cfg.Preference}  keepConnections={cfg.KeepConnections}");
                return 0;
            case "icons":
                Icons.EnsureIcoFiles(force: true);
                if (args.Length > 1) Icons.WritePreview(args[1]);
                return 0;
            case "install":
                ApplicationConfiguration.Initialize();
                return Installer.Install();
            case "uninstall":
                ApplicationConfiguration.Initialize();
                return Installer.Uninstall();
            case "install-machine":
                return Environment.IsPrivilegedProcess ? Installer.InstallMachine(args.ElementAtOrDefault(1) ?? "") : 1;
            case "uninstall-machine":
                return Environment.IsPrivilegedProcess ? Installer.UninstallMachine() : 1;
        }

        string action = cmd switch { "wifi" or "cable" => cmd, "tray" => "", _ => "toggle" };

        using var mutex = new Mutex(true, Shell.MutexName, out bool first);
        if (!first)
        {
            if (action.Length > 0) Shell.Send(action);
            return 0;
        }

        Shell.SetAppId();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);   // before anything creates a window
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        Application.ThreadException += (_, e) => Log.Write("Error: " + e.Exception);

        // Opened by hand it only shows the state; toggling is the next click.
        Application.Run(new MainForm(action is "wifi" or "cable" ? action : null));
        return 0;
    }
}
