using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using NotchIsland.Core;

namespace NotchIsland.Services;

public enum AgentState { Waiting, Busy, Idle, Unknown }

public sealed record AgentSession(string Id, string Name, string Status, AgentState State)
{
    // "needs you: permission", "working", "idle".
    public string Label => State switch
    {
        AgentState.Waiting => Status.Contains(':') ? $"needs you: {Status[(Status.IndexOf(':') + 1)..].Trim()}" : "needs you",
        AgentState.Busy => "working",
        AgentState.Idle => "idle",
        _ => "running",
    };
}

// The AI coding agent sessions running on this machine and what each is doing: working, idle or waiting for you.
// The agent keeps a small JSON state file per running session in a folder named by the "agentSessions" setting
// (empty by default, so nothing is read until it is set). Only each file's name, folder, status and process id are
// read, and only files whose process is still running count. Nothing leaves the machine.
public sealed class AgentSessions : IDisposable
{
    static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(3);

    readonly NotchSettings _settings;
    string _folder = "";
    readonly Dispatcher _dispatcher;
    readonly DispatcherTimer _poll = new() { Interval = PollEvery };
    readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(150) };
    FileSystemWatcher _watcher;
    bool _sample;

    public AgentSessions(Dispatcher dispatcher, NotchSettings settings)
    {
        _dispatcher = dispatcher;
        _settings = settings;
        _settings.Changed += key =>
        {
            if (key == "agentSessions" && !_sample)
            {
                Stop();
                Start();
            }
        };
        _poll.Tick += (_, _) => Read();
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            Read();
        };
    }

    public IReadOnlyList<AgentSession> Sessions { get; private set; } = Array.Empty<AgentSession>();

    // True once the sessions folder is set and exists; otherwise the notch shows nothing about sessions.
    public bool IsAvailable => _sample || (_folder.Length > 0 && Directory.Exists(_folder));

    // The most pressing state across all sessions for the closed notch's dot: someone waiting, else something working.
    public AgentState? Summary =>
        Sessions.Any(s => s.State == AgentState.Waiting) ? AgentState.Waiting :
        Sessions.Any(s => s.State == AgentState.Busy) ? AgentState.Busy : null;

    public event Action Changed;

    // A session moved from one state to another (it is the new reading; the old state is given).
    public event Action<AgentSession, AgentState> StateChanged;

    public void Start()
    {
        string setting = _settings.GetString("agentSessions").Trim();
        _folder = setting.Length == 0 ? "" : Path.GetFullPath(Environment.ExpandEnvironmentVariables(setting));
        if (_folder.Length == 0)
        {
            Sessions = Array.Empty<AgentSession>();
            Changed?.Invoke();
            return;
        }
        try
        {
            if (Directory.Exists(_folder))
            {
                _watcher = new FileSystemWatcher(_folder, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
                _watcher.Changed += (_, _) => Soon();
                _watcher.Created += (_, _) => Soon();
                _watcher.Deleted += (_, _) => Soon();
                _watcher.Renamed += (_, _) => Soon();
                _watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception e)
        {
            Log.Warn($"watching agent sessions failed: {e.Message}");
        }
        Read();
        // The poll catches what a watcher can miss: a session whose process ended without removing its file.
        _poll.Start();
    }

    void Stop()
    {
        _poll.Stop();
        _watcher?.Dispose();
        _watcher = null;
    }

    // Snapshot renders show made-up sessions.
    public void UseSample()
    {
        _sample = true;
        Sessions = new[]
        {
            new AgentSession("a1", "notch-island", "busy", AgentState.Busy),
            new AgentSession("b2", "website", "waiting: permission", AgentState.Waiting),
            new AgentSession("c3", "scripts", "idle", AgentState.Idle),
        };
        Changed?.Invoke();
    }

    void Soon() => _dispatcher.BeginInvoke(() =>
    {
        _settle.Stop();
        _settle.Start();
    });

    void Read()
    {
        if (_sample || _folder.Length == 0)
            return;
        var previous = Sessions.ToDictionary(s => s.Id);
        var sessions = new List<AgentSession>();
        try
        {
            if (Directory.Exists(_folder))
            {
                foreach (string path in Directory.EnumerateFiles(_folder, "*.json"))
                {
                    var session = ReadOne(path, previous);
                    if (session != null)
                        sessions.Add(session);
                }
            }
        }
        catch (Exception e)
        {
            Log.Warn($"reading agent sessions failed: {e.GetType().Name}");
            return;
        }
        sessions.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        if (sessions.SequenceEqual(Sessions))
            return;
        Sessions = sessions;
        foreach (var session in sessions)
        {
            if (previous.TryGetValue(session.Id, out var before) && before.State != session.State)
                StateChanged?.Invoke(session, before.State);
        }
        Changed?.Invoke();
    }

    // One session's file, or null when its process is gone. A file caught half-written keeps the last reading.
    static AgentSession ReadOne(string path, Dictionary<string, AgentSession> previous)
    {
        string id = Path.GetFileNameWithoutExtension(path);
        try
        {
            string text;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
                text = reader.ReadToEnd();
            if (JsonNode.Parse(text) is not JsonObject json)
                return null;
            if (!IsRunning(json))
                return null;
            id = Text(json["sessionId"]) ?? id;
            string status = Text(json["status"]) ?? "";
            string name = Text(json["name"]);
            if (string.IsNullOrWhiteSpace(name))
            {
                string folder = Text(json["cwd"]);
                name = string.IsNullOrEmpty(folder) ? id[..Math.Min(6, id.Length)] : Path.GetFileName(folder.TrimEnd('\\', '/'));
            }
            return new AgentSession(id, name, status, StateOf(status));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return previous.Values.FirstOrDefault(s => s.Id == id);
        }
    }

    static AgentState StateOf(string status) =>
        status.StartsWith("waiting", StringComparison.OrdinalIgnoreCase) ? AgentState.Waiting :
        status.StartsWith("busy", StringComparison.OrdinalIgnoreCase) ? AgentState.Busy :
        status.StartsWith("idle", StringComparison.OrdinalIgnoreCase) ? AgentState.Idle :
        AgentState.Unknown;

    static string Text(JsonNode node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // The session's process still runs, and is the same process (a reused id started at another time is not).
    static bool IsRunning(JsonObject json)
    {
        if (json["pid"] is not JsonValue pidValue || !pidValue.TryGetValue<int>(out int pid))
            return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            try
            {
                if (process.HasExited)
                    return false;
            }
            catch
            {
                // Not ours to query (another user's or an elevated process): it exists, so count it.
                return true;
            }
            if (json["procStart"] is JsonValue startValue && startValue.TryGetValue<long>(out long started))
            {
                try
                {
                    long actual = process.StartTime.ToFileTimeUtc();
                    if (Math.Abs(actual - started) > TimeSpan.TicksPerSecond * 2)
                        return false;
                }
                catch
                {
                    // Start time not readable for this process: trust the id.
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose() => Stop();
}
