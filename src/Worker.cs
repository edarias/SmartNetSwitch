using System.Text.Json;

namespace SmartNetSwitch;

public static class Paths
{
    public const string AppName = "SmartNetSwitch";

    // Per-user state. Nothing here is created by the elevated worker: it only reads config.json.
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
    public static readonly string Config = Path.Combine(Dir, "config.json");
    public static readonly string LogFile = Path.Combine(Dir, "smartnetswitch.log");
    public static readonly string Icons = Path.Combine(Dir, "icons");

    // Where --install copies the program: only administrators can write there.
    public static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName);
    public static readonly string InstalledExe = Path.Combine(InstallDir, AppName + ".exe");

    public static void Ensure() => Directory.CreateDirectory(Icons);
}

public sealed class Config
{
    /// <summary>What the user asked for: "Wifi" or "Cable". Empty = no choice made yet.</summary>
    public string Preference { get; set; } = "";
    /// <summary>Do not drop open connections when switching.</summary>
    public bool KeepConnections { get; set; }
    /// <summary>"en", "es", or empty to follow Windows.</summary>
    public string Language { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public Link? Preferred => Enum.TryParse<Link>(Preference, out var l) && l is Link.Wifi or Link.Cable ? l : null;

    public static Config Load()
    {
        try { return JsonSerializer.Deserialize<Config>(File.ReadAllText(Paths.Config)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Paths.Ensure();
            File.WriteAllText(Paths.Config, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

/// <summary>What the elevated worker reports back to the resident app, as one line over the pipe.</summary>
public sealed class ApplyResult
{
    public string Target { get; set; } = "";
    public bool Ok { get; set; }
    public string Egress { get; set; } = "";
    public int Closed { get; set; }
    public int Failed { get; set; }
    public string? Error { get; set; }
    public DateTime Time { get; set; }

    public string ToLine() => JsonSerializer.Serialize(this);

    public static ApplyResult? Parse(string line)
    {
        try { return JsonSerializer.Deserialize<ApplyResult>(line); }
        catch { return null; }
    }
}

/// <summary>
/// The only part that runs elevated: it changes the Wi-Fi metric, CHECKS which adapter
/// Windows uses afterwards, and only then drops the connections of the adapter that lost.
/// </summary>
public static class Worker
{
    public static int Apply(Link target, bool keepArg)
    {
        var res = new ApplyResult { Target = target.ToString(), Time = DateTime.Now };
        try
        {
            if (target is not (Link.Wifi or Link.Cable)) throw new ArgumentException(T.InvalidTarget);
            bool keep = keepArg || Config.Load().KeepConnections;
            var s = Net.Read();

            if (s.Wifi is null)
            {
                // Without Wi-Fi there is no metric to touch: Ethernet (if present) is already the only way out.
                res.Error = T.WifiNotConnected + ".";
            }
            else if (target == Link.Wifi)
            {
                int wifiIndex = s.Wifi.Index;
                foreach (uint metric in new uint[] { 5, 1 })
                {
                    Net.SetMetricBoth(wifiIndex, auto: false, metric);
                    s = WaitFor(Link.Wifi, 1500);
                    if (s.Egress == Link.Wifi) break;
                }
                if (s.Egress != Link.Wifi) res.Error = T.WifiNotChosen;
            }
            else
            {
                int wifiIndex = s.Wifi.Index;
                Net.SetMetricBoth(wifiIndex, auto: true, 0);
                s = WaitFor(Link.Cable, s.Cables.Count > 0 ? 1500 : 300);
                if (s.Cables.Count == 0)
                {
                    res.Error = T.CableNotConnected + ".";
                }
                else if (s.Egress != Link.Cable)
                {
                    // A fast Wi-Fi can tie or win on automatic metrics: give it a worse fixed one.
                    Net.SetMetricBoth(wifiIndex, auto: false, s.Cables.Max(c => c.Metric) + 25);
                    s = WaitFor(Link.Cable, 1500);
                    if (s.Egress != Link.Cable) res.Error = T.CableNotChosen;
                }
            }

            res.Egress = s.Egress.ToString();
            res.Ok = s.Egress == target;

            if (res.Ok && !keep)
            {
                var losers = target == Link.Wifi ? s.Cables : s.Wifi is null ? [] : [s.Wifi];
                (res.Closed, res.Failed) = Net.CloseConnections(losers);
            }
        }
        catch (Exception ex)
        {
            res.Error = ex.Message;
        }

        // Tell the resident app, if there is one. Nothing is written to disk from here.
        Shell.Send("result " + res.ToLine(), 500);
        return res.Ok ? 0 : 1;
    }

    static NetState WaitFor(Link wanted, int timeoutMs)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            var s = Net.Read();
            if (s.Egress == wanted || Environment.TickCount64 >= until) return s;
            Thread.Sleep(60);
        }
    }
}
