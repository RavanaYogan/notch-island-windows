using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NotchIsland.Core;

// The notch's own settings in a small JSON file under %APPDATA%\notch-island, the same keys as the GNOME version.
public sealed class NotchSettings
{
    public static readonly IReadOnlyDictionary<string, string> AccentColors = new Dictionary<string, string>
    {
        ["blue"] = "#0a84ff",
        ["purple"] = "#bf5af2",
        ["pink"] = "#ff375f",
        ["orange"] = "#ff9f0a",
        ["green"] = "#30d158",
        ["red"] = "#ff453a",
        ["graphite"] = "#8e8e93",
    };
    public static readonly string[] AccentOrder = { "blue", "purple", "pink", "orange", "green", "red", "graphite" };
    public static readonly IReadOnlyDictionary<string, double> PillWidths = new Dictionary<string, double>
    {
        ["small"] = 170, ["medium"] = 190, ["large"] = 230,
    };
    public static readonly IReadOnlyDictionary<string, double> PanelWidths = new Dictionary<string, double>
    {
        ["compact"] = 440, ["standard"] = 480, ["wide"] = 540,
    };
    public static readonly IReadOnlyDictionary<string, int> ParticleAmounts = new Dictionary<string, int>
    {
        ["few"] = 10, ["normal"] = 18, ["many"] = 30,
    };
    // A speed scales animation durations: calm motion takes longer, lively motion less.
    public static readonly IReadOnlyDictionary<string, double> MotionSpeeds = new Dictionary<string, double>
    {
        ["calm"] = 1.6, ["normal"] = 1, ["lively"] = 0.6,
    };
    public static readonly IReadOnlyDictionary<string, EqualizerSize> EqualizerSizes = new Dictionary<string, EqualizerSize>
    {
        ["small"] = new(2, 10, 2, 2),
        ["medium"] = new(3, 13, 2, 3),
        ["large"] = new(4, 17, 3, 4),
    };

    static readonly Dictionary<string, object> Defaults = new()
    {
        ["accent"] = "blue",
        ["panelStyle"] = "system",
        // Appearance: a notch hanging from the screen's top edge, or an island floating just under it.
        ["shape"] = "notch",
        // How the music card draws how far the song has played.
        ["progressStyle"] = "wave",
        // Behind the music card: the cover's colours, or the plain surface.
        ["mediaBackdrop"] = "cover",
        // What plays beside the artwork on the closed media pill.
        ["pillVisualizer"] = "pixels",
        ["pillSize"] = "medium",
        ["panelWidth"] = "standard",
        ["clock24h"] = false,
        ["lyrics"] = true,
        ["particles"] = true,
        ["particleAmount"] = "normal",
        ["particleSpeed"] = "normal",
        ["equalizer"] = true,
        ["equalizerStyle"] = "wave",
        ["equalizerSize"] = "medium",
        ["equalizerSpeed"] = "normal",
        ["alerts"] = true,
        // How a notification pop-up arrives: smooth, slide, pop or bounce.
        ["alertAnimation"] = "smooth",
        // The app's icon on pop-ups and in the notification lists.
        ["alertIcons"] = true,
        // Pop-ups grow to fit the whole message instead of one short line.
        ["alertDynamic"] = false,
        // What the closed notch shows for unread notifications: the number, the newest app's icon, or nothing.
        ["closedBadge"] = "number",
        ["osd"] = true,
        // Win+A opens the notch's control centre in place of Windows' quick settings.
        ["quickSettings"] = true,
        ["slimOverMaximized"] = false,
        // Appearance: the resting notch is a thin strip along the top edge that opens when the pointer comes over it,
        // so it never sits over the middle of a window's title bar. Pop-ups, volume and live activities still show.
        ["slimStrip"] = false,
        ["startWithWindows"] = false,
        // Once a day, ask GitHub whether a newer release is out, and show a short pill when it is.
        ["updateCheck"] = true,
        ["updateCheckedAt"] = "",
        ["githubUser"] = "",
        ["terminalShell"] = "powershell",
        ["webHome"] = "https://www.bing.com",
        // The control centre's tiles in the order the user arranged them, as a comma-separated list of tile names.
        ["controlOrder"] = "",
        // ASUS laptops: the operating mode picked in the control centre for the charger and for the battery. Empty
        // follows Armoury Crate's mode for that power source.
        ["performanceModeAc"] = "",
        ["performanceModeDc"] = "",
        // AI plan usage: a sign-in file holding an access token, the usage address and one extra "Name: value"
        // header. All empty by default; the usage tab only appears once they are filled in.
        ["usageCredentials"] = "",
        ["usageEndpoint"] = "",
        ["usageHeader"] = "",
        // AI agent sessions: the folder where the agent keeps one JSON state file per running session (pid, status,
        // name, cwd). Empty by default; the session dots only appear once it is set.
        ["agentSessions"] = "",
        // How the notch is drawn. "software" works the same on every PC (old or virtual graphics, remote desktop) and
        // uses far less memory: the see-through notch window is copied back from the graphics card on every frame
        // anyway, so the card gains little. "gpu" draws with the graphics card. Read at start.
        ["rendering"] = "software",
    };

    // Declared before Allowed, which uses it: static fields are set in the order they are written.
    static readonly string[] PerformanceModes = { "", "windows", "silent", "performance", "turbo" };

    static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["accent"] = AccentOrder,
        ["panelStyle"] = new[] { "system", "dark", "light" },
        ["shape"] = new[] { "notch", "island" },
        ["progressStyle"] = new[] { "wave", "pixels", "comet", "shape", "simple", "hearts", "dots" },
        ["mediaBackdrop"] = new[] { "cover", "plain" },
        ["pillVisualizer"] = new[] { "pixels", "bars" },
        ["alertAnimation"] = new[] { "smooth", "slide", "pop", "bounce" },
        ["closedBadge"] = new[] { "number", "icon", "off" },
        ["rendering"] = new[] { "software", "gpu" },
        ["pillSize"] = PillWidths.Keys.ToArray(),
        ["panelWidth"] = PanelWidths.Keys.ToArray(),
        ["particleAmount"] = ParticleAmounts.Keys.ToArray(),
        ["particleSpeed"] = MotionSpeeds.Keys.ToArray(),
        ["equalizerStyle"] = new[] { "wave", "bars", "pixels", "dots" },
        ["equalizerSize"] = EqualizerSizes.Keys.ToArray(),
        ["equalizerSpeed"] = MotionSpeeds.Keys.ToArray(),
        ["terminalShell"] = new[] { "powershell", "pwsh", "cmd" },
        ["performanceModeAc"] = PerformanceModes,
        ["performanceModeDc"] = PerformanceModes,
    };

    // Keys the reset button leaves alone, like the GNOME version keeps the clock format.
    static readonly HashSet<string> KeptOnReset = new() { "clock24h", "startWithWindows", "githubUser", "webHome", "usageCredentials", "usageEndpoint", "usageHeader", "agentSessions", "rendering", "performanceModeAc", "performanceModeDc", "updateCheckedAt" };

    readonly string _directory;
    readonly string _path;
    readonly Dictionary<string, object> _values;

    public event Action<string> Changed;

    public NotchSettings()
    {
        _directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "notch-island");
        _path = Path.Combine(_directory, "settings.json");
        _values = new Dictionary<string, object>(Defaults);
        foreach (var (key, value) in Read())
            _values[key] = value;
    }

    public string ConfigDirectory => _directory;

    public string GetString(string key) => (string)_values[key];
    public bool GetBool(string key) => (bool)_values[key];

    public string Accent => NotchSettings.AccentColors[GetString("accent")];

    public void Set(string key, object value)
    {
        if (!IsValid(key, value) || Equals(_values[key], value))
            return;
        _values[key] = value;
        Write();
        Changed?.Invoke(key);
    }

    public void Reset()
    {
        var changed = Defaults.Keys.Where(k => !KeptOnReset.Contains(k) && !Equals(_values[k], Defaults[k])).ToList();
        if (changed.Count == 0)
            return;
        foreach (var key in changed)
            _values[key] = Defaults[key];
        Write();
        foreach (var key in changed)
            Changed?.Invoke(key);
    }

    static bool IsValid(string key, object value)
    {
        if (!Defaults.TryGetValue(key, out var def) || value == null || value.GetType() != def.GetType())
            return false;
        return !Allowed.TryGetValue(key, out var allowed) || allowed.Contains((string)value);
    }

    // Unknown keys and invalid values in the file are ignored, so a hand-edited file cannot break the notch.
    IEnumerable<(string, object)> Read()
    {
        var result = new List<(string, object)>();
        try
        {
            if (!File.Exists(_path))
                return result;
            var node = JsonNode.Parse(File.ReadAllText(_path)) as JsonObject;
            if (node == null)
                return result;
            foreach (var (key, json) in node)
            {
                if (json is not JsonValue jv)
                    continue;
                object value = jv.GetValueKind() switch
                {
                    JsonValueKind.String => jv.GetValue<string>(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null,
                };
                if (IsValid(key, value))
                    result.Add((key, value));
            }
        }
        catch (Exception e)
        {
            Log.Warn($"reading {_path} failed: {e.Message}");
        }
        return result;
    }

    void Write()
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var obj = new JsonObject();
            foreach (var (key, value) in _values)
                obj[key] = value is bool b ? JsonValue.Create(b) : JsonValue.Create((string)value);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.Move(tmp, _path, true);
        }
        catch (Exception e)
        {
            Log.Warn($"saving {_path} failed: {e.Message}");
        }
    }
}

public readonly record struct EqualizerSize(double Width, double Height, double Gap, double Pixel);
