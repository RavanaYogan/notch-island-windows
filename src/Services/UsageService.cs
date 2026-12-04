using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Threading;
using NotchIsland.Core;

namespace NotchIsland.Services;

public sealed record UsageLimit(string Label, double Percent, DateTime? ResetsAt);

public enum UsageState { NotConfigured, Loading, Ready, SignInExpired, Failed }

// Plan usage of an AI subscription: how much of each limit (the current session, the week) is used and when it
// resets. The sign-in file, the usage address and an extra header come from the settings; the access token is
// read from that file on every check and never stored, logged or refreshed here.
public sealed class UsageService : IDisposable
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    static readonly TimeSpan PollEvery = TimeSpan.FromMinutes(5);

    readonly NotchSettings _settings;
    readonly DispatcherTimer _poll = new() { Interval = PollEvery };
    bool _busy;

    public UsageService(NotchSettings settings)
    {
        _settings = settings;
        _poll.Tick += async (_, _) => await RefreshAsync();
    }

    public UsageState State { get; private set; } = UsageState.NotConfigured;
    public IReadOnlyList<UsageLimit> Limits { get; private set; } = Array.Empty<UsageLimit>();
    public string Plan { get; private set; } = "";
    public DateTime? UpdatedAt { get; private set; }

    public event Action Changed;

    // Snapshot renders show made-up readings and never call the usage address.
    public bool IsSample { get; private set; }

    public void UseSample()
    {
        IsSample = true;
        Plan = "pro";
        Limits = new[]
        {
            new UsageLimit("Session", 34, DateTime.Now.AddHours(2.5)),
            new UsageLimit("Weekly", 86, DateTime.Now.AddDays(3)),
        };
        UpdatedAt = DateTime.Now;
        State = UsageState.Ready;
        Changed?.Invoke();
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_settings.GetString("usageCredentials")) &&
        Uri.TryCreate(_settings.GetString("usageEndpoint"), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    public async void Start()
    {
        if (!IsConfigured)
            return;
        State = UsageState.Loading;
        await RefreshAsync();
        _poll.Start();
    }

    // When the tab opens: a check unless the last one is fresh.
    public async void RefreshIfStale()
    {
        if (IsConfigured && (UpdatedAt == null || DateTime.Now - UpdatedAt > TimeSpan.FromMinutes(1)))
            await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_busy || IsSample || !IsConfigured)
            return;
        _busy = true;
        try
        {
            var (token, expiresAt, plan) = ReadSignIn();
            Plan = plan;
            if (token == null || (expiresAt is DateTime expiry && expiry < DateTime.UtcNow))
            {
                State = UsageState.SignInExpired;
                return;
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, _settings.GetString("usageEndpoint"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            string header = _settings.GetString("usageHeader");
            int colon = header.IndexOf(':');
            if (colon > 0)
                request.Headers.TryAddWithoutValidation(header[..colon].Trim(), header[(colon + 1)..].Trim());
            using var response = await Http.SendAsync(request);
            if ((int)response.StatusCode is 401 or 403)
            {
                State = UsageState.SignInExpired;
                return;
            }
            if (!response.IsSuccessStatusCode)
            {
                Log.Warn($"usage check answered {(int)response.StatusCode}");
                State = UsageState.Failed;
                return;
            }
            var limits = ParseLimits(JsonNode.Parse(await response.Content.ReadAsStringAsync()));
            Limits = limits;
            UpdatedAt = DateTime.Now;
            State = limits.Count > 0 ? UsageState.Ready : UsageState.Failed;
        }
        catch (Exception e)
        {
            Log.Warn($"usage check failed: {e.GetType().Name}");
            State = UsageState.Failed;
        }
        finally
        {
            _busy = false;
            Changed?.Invoke();
        }
    }

    // The sign-in file holds one or more entries; the first top-level object with an access token is the one used.
    (string Token, DateTime? ExpiresAt, string Plan) ReadSignIn()
    {
        string path = Environment.ExpandEnvironmentVariables(_settings.GetString("usageCredentials"));
        if (!File.Exists(path))
            return (null, null, "");
        if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root)
            return (null, null, "");
        foreach (var (_, node) in root)
        {
            if (node is not JsonObject entry || entry["accessToken"]?.GetValue<string>() is not { Length: > 0 } token)
                continue;
            DateTime? expires = null;
            if (entry["expiresAt"] is JsonValue value && value.TryGetValue<long>(out long ms))
                expires = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
            string plan = entry["subscriptionType"] is JsonValue p && p.TryGetValue<string>(out var s) ? s : "";
            return (token, expires, plan);
        }
        return (null, null, "");
    }

    // A "limits" list is preferred; otherwise every top-level object with a utilisation and a reset time counts.
    static List<UsageLimit> ParseLimits(JsonNode json)
    {
        var result = new List<UsageLimit>();
        if (json is not JsonObject root)
            return result;
        if (root["limits"] is JsonArray limits)
        {
            foreach (var node in limits.OfType<JsonObject>())
            {
                double? percent = Number(node["percent_precise"]) ?? Number(node["percent"]);
                if (percent == null)
                    continue;
                result.Add(new UsageLimit(LabelOf(node["kind"]?.GetValue<string>() ?? node["group"]?.GetValue<string>() ?? "Limit"),
                    percent.Value, ResetOf(node)));
            }
        }
        if (result.Count > 0)
            return result;
        foreach (var (key, node) in root)
        {
            if (node is JsonObject window && Number(window["utilization"]) is double used && ResetKeys.Any(window.ContainsKey))
                result.Add(new UsageLimit(LabelOf(key), used, ResetOf(window)));
        }
        return result;
    }

    static double? Number(JsonNode node) =>
        node is JsonValue value && value.TryGetValue<double>(out double number) ? number : null;

    static readonly string[] ResetKeys = { "resets_at", "reset_at", "resetsAt", "resetAt" };

    static DateTime? ResetOf(JsonObject node) =>
        ResetKeys.Select(key => Time(node[key])).FirstOrDefault(time => time != null);

    // An ISO date and time, or seconds (or milliseconds) since 1970.
    static DateTime? Time(JsonNode node)
    {
        if (node is not JsonValue value)
            return null;
        if (value.TryGetValue<string>(out var text))
        {
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
                return time.LocalDateTime;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? FromEpoch(parsed) : null;
        }
        return value.TryGetValue<double>(out double number) ? FromEpoch(number) : null;
    }

    static DateTime? FromEpoch(double number)
    {
        if (number <= 0)
            return null;
        long ms = (long)(number > 1e11 ? number : number * 1000);
        return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
    }

    static string LabelOf(string kind) => kind switch
    {
        "session" or "five_hour" => "Session",
        "weekly_all" or "seven_day" => "Weekly",
        _ => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(kind.Replace('_', ' ')),
    };

    public void Dispose() => _poll.Stop();
}
