using System.Diagnostics;

namespace SmartNetSwitch;

/// <summary>
/// The resident app: a window that is never shown, only there to own a message loop.
/// It listens to the network and paints the REAL state on the pinned shortcut and in the tray.
/// </summary>
public sealed class MainForm : Form
{
    readonly NotifyIcon _tray = new();
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 250 };
    readonly System.Windows.Forms.Timer _timeout = new() { Interval = 9000 };
    readonly Config _cfg = Config.Load();
    readonly bool _firstRun = !File.Exists(Paths.Config);
    readonly ToolStripMenuItem _header, _miWifi, _miCable, _miMove, _miStartup, _miLanguage, _miLangAuto, _miLangEn, _miLangEs, _miInstall, _miExit;
    readonly string? _initialAction;

    NetState _state = Net.Read();
    Link? _pending;            // a change that was asked for and the network has not confirmed yet
    DateTime _pendingSince;
    ApplyResult? _lastResult;  // the last answer from the elevated worker
    bool _healTried;
    (Link, bool, bool)? _shownIcon;
    (Link, bool, bool)? _shortcutIcon;
    long _lastClick;

    public MainForm(string? initialAction)
    {
        _initialAction = initialAction;

        ShowInTaskbar = false;

        var menu = new ContextMenuStrip();
        _header = new ToolStripMenuItem("…") { Enabled = false };
        _miWifi = new ToolStripMenuItem("", null, (_, _) => Switch(Link.Wifi));
        _miCable = new ToolStripMenuItem("", null, (_, _) => Switch(Link.Cable));
        _miMove = new ToolStripMenuItem("", null, (_, _) =>
        {
            _cfg.KeepConnections = !_cfg.KeepConnections; _cfg.Save(); Render();
        });
        _miStartup = new ToolStripMenuItem("", null, (_, _) =>
        {
            Shell.StartsWithWindows = !Shell.StartsWithWindows; Render();
        });
        _miLangAuto = new ToolStripMenuItem("", null, (_, _) => SetLanguage(""));
        _miLangEn = new ToolStripMenuItem("English", null, (_, _) => SetLanguage("en"));
        _miLangEs = new ToolStripMenuItem("Español", null, (_, _) => SetLanguage("es"));
        _miLanguage = new ToolStripMenuItem("");
        _miLanguage.DropDownItems.AddRange([_miLangAuto, _miLangEn, _miLangEs]);
        _miInstall = new ToolStripMenuItem("", null, (_, _) => RunSelf(Installer.RunningInstalled ? "--uninstall" : "--install"));
        _miExit = new ToolStripMenuItem("", null, (_, _) => Close());
        menu.Items.AddRange([_header, new ToolStripSeparator(), _miWifi, _miCable, new ToolStripSeparator(),
            _miMove, _miStartup, _miLanguage, new ToolStripSeparator(), _miInstall, _miExit]);

        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Toggle(); };

        _debounce.Tick += (_, _) => { _debounce.Stop(); OnNetworkChanged(); };
        _timeout.Tick += (_, _) => { _timeout.Stop(); if (_pending is Link t) Fail(t, null); };

        if (_cfg.Preferred is null && _state.Egress is Link.Wifi or Link.Cable)
        {
            _cfg.Preference = _state.Egress.ToString();
            _cfg.Save();
        }
    }

    protected override void SetVisibleCore(bool value)
    {
        // Never visible. The first call (from Application.Run) is the startup signal.
        if (!IsHandleCreated) { CreateHandle(); Start(); }
        base.SetVisibleCore(false);
    }

    void Start()
    {
        Icons.EnsureIcoFiles();
        Render();
        _tray.Visible = true;

        Net.Watch(() => Post(() => { _debounce.Stop(); _debounce.Start(); }));
        Shell.Listen(line => Post(() => OnLine(line)));

        if (_initialAction is not null) OnLine(_initialAction);
        else OnNetworkChanged();

        if (_firstRun && !Installer.RunningInstalled)
            _tray.ShowBalloonTip(8000, T.RunningInTray, T.RunningInTrayHint, ToolTipIcon.Info);
    }

    void Post(Action action)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); } catch { }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _tray.Visible = false;
        _tray.Dispose();
        base.OnFormClosed(e);
    }

    // ---- lines from the pipe: another instance, or the elevated worker ----
    void OnLine(string line)
    {
        if (line.StartsWith("result ", StringComparison.Ordinal))
        {
            OnWorkerResult(ApplyResult.Parse(line[7..]));
            return;
        }
        switch (line.ToLowerInvariant())
        {
            case "toggle": Toggle(); break;
            case "wifi": Switch(Link.Wifi); break;
            case "cable": Switch(Link.Cable); break;
            case "quit": Close(); break;
        }
    }

    Link NextTarget() => _state.Egress switch
    {
        Link.Wifi => Link.Cable,
        Link.Cable => Link.Wifi,
        _ => _cfg.Preferred == Link.Wifi ? Link.Cable : Link.Wifi,
    };

    void Toggle()
    {
        long now = Environment.TickCount64;
        if (now - _lastClick < 600) return;   // a double click is one change
        _lastClick = now;
        Switch(NextTarget());
    }

    void Switch(Link target, bool automatic = false)
    {
        if (_pending is not null) return;
        _state = Net.Read();

        if (target == Link.Wifi && _state.Wifi is null)
        {
            Render();
            if (!automatic) Toast(T.WifiNotConnected, T.NothingToChange(T.Title(_state)));
            return;
        }

        _cfg.Preference = target.ToString();
        _cfg.Save();
        _healTried = true;

        if (target == Link.Cable && _state.Cables.Count == 0)
        {
            // Stays as the preference: the metric goes back to automatic and Ethernet wins when it shows up.
            Task.Run(() => Shell.Elevate(target));
            Render();
            if (!automatic) Toast(T.CableNotConnected, T.CablePreferredLater);
            return;
        }

        _pending = target;
        _pendingSince = DateTime.Now;
        _timeout.Stop(); _timeout.Start();
        Render();

        Task.Run(() => Shell.Elevate(target)).ContinueWith(t =>
        {
            if (t.IsFaulted || !t.Result) Post(() => { if (_pending == target) Fail(target, T.NoAdmin); });
        });
    }

    // ---- whatever the network says ----
    void OnNetworkChanged()
    {
        _state = Net.Read();

        if (_pending is Link t && _state.Egress == t && WorkerAnswered())
        {
            _pending = null;
            _timeout.Stop();
        }

        var pref = _cfg.Preferred;
        if (_state.Egress == pref) _healTried = false;
        else if (_pending is null && pref is Link p && _state.Egress is Link.Wifi or Link.Cable && !_healTried)
        {
            // The network is not where it was asked to be although the preferred adapter is there: re-apply once.
            bool available = p == Link.Wifi ? _state.Wifi?.HasGateway == true : _state.Cables.Count > 0;
            if (available) { _healTried = true; Log.Write($"Re-applying preference {p} (egress was {_state.Egress})"); Switch(p, automatic: true); return; }
        }
        Render();
    }

    /// <summary>The elevated worker already answered for this change.</summary>
    bool WorkerAnswered() => _lastResult is { } r && r.Time >= _pendingSince.AddSeconds(-1);

    void OnWorkerResult(ApplyResult? r)
    {
        if (r is null) return;
        _lastResult = r;
        if (!r.Ok) Log.Write($"Worker: {r.Target} failed, egress={r.Egress}: {r.Error}");
        if (_pending is not Link t || !WorkerAnswered()) return;
        if (r.Ok) OnNetworkChanged();
        else Fail(t, r.Error);
    }

    void Fail(Link target, string? reason)
    {
        _pending = null;
        _timeout.Stop();
        _state = Net.Read();
        Render();
        if (_state.Egress == target) return;   // it got there after all
        reason ??= (WorkerAnswered() ? _lastResult!.Error : null) ?? T.NoResponse;
        Log.Write($"Could not switch to {target}: {reason}");
        Toast(T.CouldNotSwitch(target), $"{T.Title(_state)}. {reason}");
    }

    // ---- menu actions ----
    void SetLanguage(string language)
    {
        _cfg.Language = language;
        _cfg.Save();
        T.Use(language);
        Render();
    }

    static void RunSelf(string argument)
    {
        // A separate process: installing has to stop this one to replace or remove its files.
        try { Process.Start(new ProcessStartInfo(Shell.Exe, argument) { UseShellExecute = false }); }
        catch (Exception ex) { Log.Write($"{argument}: {ex.Message}"); }
    }

    // ---- painting ----
    string? Mismatch()
    {
        if (_pending is not null || _cfg.Preferred is not Link p || _state.Egress == p) return null;
        if (_state.Egress is not (Link.Wifi or Link.Cable)) return null;
        return p == Link.Cable
            ? _state.Cables.Count == 0 ? T.PreferCableNotConnected : T.PreferCableButWifi
            : _state.Wifi is null ? T.PreferWifiNotConnected : T.PreferWifiButCable;
    }

    void Render()
    {
        var s = _state;
        string? mismatch = Mismatch();

        var key = (_pending ?? s.Egress, _pending is not null, mismatch is not null);
        if (_shownIcon != key)
        {
            _shownIcon = key;
            _tray.Icon = Icons.Get(key.Item1, key.Item2, key.Item3, SystemInformation.SmallIconSize.Width);
        }

        string title = _pending is Link t ? T.Switching(t) : T.Title(s);
        string detail = string.Join(" · ", new[] { s.SourceIp, Net.FormatSpeed(s.EgressAdapter?.Speed ?? 0), s.EgressAdapter?.Name }.Where(x => !string.IsNullOrEmpty(x)));

        string tip = string.Join("\n", new[] { title, detail, mismatch, _pending is null ? T.ClickHint(NextTarget()) : null }.Where(x => !string.IsNullOrEmpty(x)));
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;

        _header.Text = detail.Length > 0 ? $"{title}  ({detail})" : title;
        _miWifi.Text = T.UseWifi;
        _miCable.Text = T.UseCable;
        _miMove.Text = T.MoveConnections;
        _miStartup.Text = T.StartWithWindows;
        _miLanguage.Text = T.Language;
        _miLangAuto.Text = T.LanguageAuto;
        _miInstall.Text = Installer.RunningInstalled ? T.UninstallItem : T.InstallItem;
        _miExit.Text = T.Exit;

        _miWifi.Checked = _cfg.Preferred == Link.Wifi;
        _miCable.Checked = _cfg.Preferred == Link.Cable;
        _miWifi.Enabled = _miCable.Enabled = _pending is null;
        _miMove.Checked = !_cfg.KeepConnections;
        _miStartup.Checked = Shell.StartsWithWindows;
        _miLangAuto.Checked = _cfg.Language is not ("en" or "es");
        _miLangEn.Checked = _cfg.Language == "en";
        _miLangEs.Checked = _cfg.Language == "es";

        // The icon pinned to the taskbar: the real state, repainted at once.
        var shortcut = (s.Egress, mismatch is not null, T.Es);
        if (_pending is null && _shortcutIcon != shortcut)
        {
            _shortcutIcon = shortcut;
            Shell.SyncShortcuts(Icons.IcoPath(s.Egress, shortcut.Item2), T.ShortcutTip(T.Title(s), mismatch, NextTarget()));
        }
    }

    void Toast(string title, string text) => _tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Warning);
}
