using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Threading;
using NotchIsland.Core;

namespace NotchIsland.Services;

// A newer release: its version, its release page, and the zip for this PC with the SHA-256 GitHub lists for it (null
// when the release has no such zip or no checksum; then the page is offered instead of an in-place update).
public sealed record UpdateInfo(string Version, string Url, string ZipUrl = null, string Sha256 = null)
{
    public bool CanInstall => ZipUrl != null && Sha256 != null;
}

// About once a day, asks GitHub for the newest release of Notch Island and says when it is newer than this copy.
// It only reads the public release list; nothing about the PC or its use is sent. Off with "updateCheck" in the
// settings. Nothing is downloaded here: the notch offers the update, and Updater installs it only when the user
// presses Update.
public sealed class UpdateService : IDisposable
{
    const string LatestUrl = "https://api.github.com/repos/RavanaYogan/notch-island-windows/releases/latest";
    const string ReleasesPage = "https://github.com/RavanaYogan/notch-island-windows/releases/";
    static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);
    static readonly TimeSpan FirstWait = TimeSpan.FromMinutes(1);
    static readonly TimeSpan RetryWait = TimeSpan.FromHours(1);
    // Declared before Http: static fields start in the order written, and CreateClient reads Current.
    // The version this copy was built as, from the project file.
    public static Version Current { get; } = Trim(typeof(UpdateService).Assembly.GetName().Version);
    static readonly HttpClient Http = CreateClient();

    readonly NotchSettings _settings;
    readonly DispatcherTimer _timer = new();
    bool _started, _busy;

    public UpdateService(NotchSettings settings)
    {
        _settings = settings;
        _timer.Tick += async (_, _) =>
        {
            _timer.Stop();
            bool ok = await CheckAsync();
            Schedule(ok ? null : RetryWait);
        };
    }

    public event Action<UpdateInfo> Available;

    public void Start()
    {
        if (_started)
            return;
        _started = true;
        _settings.Changed += key =>
        {
            if (key == "updateCheck")
                Schedule(null);
        };
        Schedule(null);
    }

    // The next check comes a day after the last one, and never sooner than a minute after start, so a restart
    // does not ask again and the first check stays out of the way of startup.
    void Schedule(TimeSpan? after)
    {
        _timer.Stop();
        if (!_started || !_settings.GetBool("updateCheck"))
            return;
        var wait = after ?? LastCheck() + CheckEvery - DateTime.UtcNow;
        _timer.Interval = wait < FirstWait ? FirstWait : wait;
        _timer.Start();
    }

    DateTime LastCheck() =>
        DateTime.TryParse(_settings.GetString("updateCheckedAt"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
            ? at.ToUniversalTime()
            : DateTime.MinValue;

    // True when GitHub answered, newer release or not; false when the check should be tried again soon.
    async Task<bool> CheckAsync()
    {
        if (_busy || !_settings.GetBool("updateCheck"))
            return true;
        _busy = true;
        try
        {
            using var response = await Http.GetAsync(LatestUrl);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warn($"update check: GitHub answered {(int)response.StatusCode}");
                return false;
            }
            var release = JsonNode.Parse(await response.Content.ReadAsStringAsync()) as JsonObject;
            _settings.Set("updateCheckedAt", DateTime.UtcNow.ToString("o"));
            string tag = release?["tag_name"]?.GetValue<string>() ?? "";
            string text = tag.TrimStart('v', 'V').Trim();
            if (!Version.TryParse(text, out var latest) || Trim(latest) <= Current)
                return true;
            // Only ever open this project's own release pages.
            string url = release?["html_url"]?.GetValue<string>() ?? "";
            if (!url.StartsWith(ReleasesPage, StringComparison.Ordinal))
                url = ReleasesPage + "latest";
            var (zipUrl, sha256) = ZipOf(release, tag);
            Available?.Invoke(new UpdateInfo(text, url, zipUrl, sha256));
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"update check failed: {e.Message}");
            return false;
        }
        finally
        {
            _busy = false;
        }
    }

    // The release's zip for this PC's processor (NotchIsland-v2.4.8-win-x64.zip) and the SHA-256 GitHub lists for it.
    // Only a download from this project's own releases is accepted.
    static (string Url, string Sha256) ZipOf(JsonObject release, string tag)
    {
        string rid = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.Arm64 => "win-arm64",
            System.Runtime.InteropServices.Architecture.X86 => "win-x86",
            _ => "win-x64",
        };
        string name = $"NotchIsland-{tag}-{rid}.zip";
        if (release?["assets"] is not JsonArray assets)
            return (null, null);
        foreach (var asset in assets)
        {
            if (asset?["name"]?.GetValue<string>() != name)
                continue;
            string url = asset["browser_download_url"]?.GetValue<string>() ?? "";
            string digest = asset["digest"]?.GetValue<string>() ?? "";
            if (!url.StartsWith(DownloadPrefix, StringComparison.Ordinal) || !digest.StartsWith("sha256:", StringComparison.Ordinal))
                return (null, null);
            string sha = digest["sha256:".Length..];
            return sha.Length == 64 ? (url, sha) : (null, null);
        }
        return (null, null);
    }

    const string DownloadPrefix = "https://github.com/RavanaYogan/notch-island-windows/releases/download/";

    // 2.2 and 2.2.0 are the same release; the fourth part is never used.
    static Version Trim(Version v) => v == null ? new Version(0, 0, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));

    static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NotchIsland", Current.ToString()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public void Dispose() => _timer.Stop();
}
