using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Win32;
using NotchIsland.Core;

namespace NotchIsland.Services;

// A site in the web tab. Kind picks the drawn logo for the sites the notch knows; any other site gets a letter tile.
public sealed record WebSite(string Name, string Url, string Kind = "")
{
    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var uri) ? uri.Host.Replace("www.", "") : Url;
}

// The web tab's sites, kept in sites.json beside the settings. Sites open in Brave as their own app windows, with
// the profile's sign-ins; without Brave they open in the default browser. Nothing is fetched by the notch itself.
public sealed class WebSites
{
    public static readonly IReadOnlyList<WebSite> Defaults = new[]
    {
        new WebSite("YT Music", "https://music.youtube.com/", "ytmusic"),
        new WebSite("YouTube", "https://www.youtube.com/", "youtube"),
        new WebSite("Spotify", "https://open.spotify.com/", "spotify"),
    };

    readonly string _path;
    readonly List<WebSite> _sites;
    // The app window each site opened in this session, so a second click brings it back instead of opening another.
    readonly Dictionary<string, IntPtr> _windows = new();

    public event Action Changed;

    public WebSites(string configDirectory)
    {
        _path = Path.Combine(configDirectory, "sites.json");
        _sites = Read() ?? Defaults.ToList();
    }

    public IReadOnlyList<WebSite> Sites => _sites;

    public static string BravePath { get; } = FindBrave();
    public static bool HasBrave => BravePath != null;

    // An address typed by hand: "example.com" becomes https://example.com/. Only web addresses are taken.
    public static Uri Parse(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0)
            return null;
        if (!text.Contains("://", StringComparison.Ordinal))
            text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return null;
        return uri.Host.Contains('.') || uri.IsLoopback ? uri : null;
    }

    public bool Add(Uri uri)
    {
        string url = uri.AbsoluteUri;
        if (_sites.Any(s => string.Equals(s.Url.TrimEnd('/'), url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
            return false;
        _sites.Add(new WebSite(NameOf(uri), url, KindOf(uri)));
        Save();
        return true;
    }

    public void Remove(WebSite site)
    {
        if (_sites.Remove(site))
            Save();
    }

    // "github.com" reads as "Github", "bbc.co.uk" as "Bbc": the part before the domain ending.
    static string NameOf(Uri uri)
    {
        var parts = uri.Host.Replace("www.", "").Split('.');
        string word = parts.Length >= 2 ? parts[^2] : parts[0];
        if (parts.Length >= 3 && parts[^2].Length <= 3)
            word = parts[^3];
        return word.Length == 0 ? uri.Host : char.ToUpperInvariant(word[0]) + word[1..];
    }

    static string KindOf(Uri uri) => uri.Host.Replace("www.", "") switch
    {
        "music.youtube.com" => "ytmusic",
        "youtube.com" or "m.youtube.com" => "youtube",
        "open.spotify.com" or "spotify.com" => "spotify",
        _ => "",
    };

    public void Open(WebSite site)
    {
        IntPtr known;
        lock (_windows)
            _windows.TryGetValue(site.Url, out known);
        if (known != IntPtr.Zero && IsWindow(known))
        {
            if (IsIconic(known))
                ShowWindow(known, SW_RESTORE);
            SetForegroundWindow(known);
            return;
        }
        try
        {
            if (BravePath == null)
            {
                Process.Start(new ProcessStartInfo(site.Url) { UseShellExecute = true });
                return;
            }
            var before = BraveWindows();
            Process.Start(new ProcessStartInfo(BravePath, $"--app=\"{site.Url}\"") { UseShellExecute = false });
            _ = Task.Run(() => RememberWindow(site.Url, before));
        }
        catch (Exception e)
        {
            Log.Warn($"opening {site.Host} failed: {e.Message}");
        }
    }

    // Brave opens the app window a moment after it starts; the first new Brave window is the one.
    async Task RememberWindow(string url, HashSet<IntPtr> before)
    {
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            var added = BraveWindows().FirstOrDefault(w => !before.Contains(w));
            if (added != IntPtr.Zero)
            {
                lock (_windows)
                    _windows[url] = added;
                return;
            }
        }
    }

    static HashSet<IntPtr> BraveWindows()
    {
        var ids = Process.GetProcessesByName("brave").Select(p =>
        {
            using (p)
                return (uint)p.Id;
        }).ToHashSet();
        var found = new HashSet<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd))
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (ids.Contains(pid))
                    found.Add(hwnd);
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    static string FindBrave()
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\brave.exe");
            if (key?.GetValue(null) is string path && File.Exists(path))
                return path;
        }
        foreach (var folder in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        })
        {
            string path = Path.Combine(folder, "BraveSoftware", "Brave-Browser", "Application", "brave.exe");
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    // A missing or broken file gives the default sites; entries that are not web addresses are dropped.
    List<WebSite> Read()
    {
        try
        {
            if (!File.Exists(_path))
                return null;
            if (JsonNode.Parse(File.ReadAllText(_path)) is not JsonArray list)
                return null;
            var sites = new List<WebSite>();
            foreach (var node in list)
            {
                if (node is not JsonObject entry || Parse(entry["url"]?.GetValue<string>()) is not Uri uri)
                    continue;
                string name = entry["name"]?.GetValue<string>();
                sites.Add(new WebSite(string.IsNullOrWhiteSpace(name) ? NameOf(uri) : name.Trim(), uri.AbsoluteUri, KindOf(uri)));
            }
            return sites;
        }
        catch (Exception e)
        {
            Log.Warn($"reading {_path} failed: {e.Message}");
            return null;
        }
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var list = new JsonArray(_sites.Select(s => (JsonNode)new JsonObject { ["name"] = s.Name, ["url"] = s.Url }).ToArray());
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, list.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.Move(tmp, _path, true);
        }
        catch (Exception e)
        {
            Log.Warn($"saving {_path} failed: {e.Message}");
        }
        Changed?.Invoke();
    }

    const int SW_RESTORE = 9;

    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
