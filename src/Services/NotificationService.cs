using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using NotchIsland.Core;
using NotchIsland.Interop;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace NotchIsland.Services;

public sealed class NotificationItem
{
    public uint Id { get; init; }
    public string AppId { get; init; } = "";
    public string AppName { get; init; } = "";
    public ImageSource AppIcon { get; set; }
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public DateTime Time { get; init; } = DateTime.Now;
}

public enum NotificationAccess { Unknown, Allowed, Denied, Unavailable }

// The toasts in the Windows notification centre, read through the system notification listener. New ones are
// announced so the notch can pop them; each carries the icon of the app that sent it.
public sealed class NotificationService : IDisposable
{
    const int PollMs = 1500;
    static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(5);

    readonly Dispatcher _ui;
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(PollMs) };
    UserNotificationListener _listener;
    readonly HashSet<uint> _known = new();
    readonly HashSet<uint> _unread = new();
    bool _first = true;
    bool _reading;
    // Toasts dismissed from the notch. Windows takes a moment to drop them (or keeps one it will not let go), so a read
    // in between must not bring them back or announce them again. An id leaves this set once Windows stops listing it.
    readonly HashSet<uint> _dismissed = new();
    int _startAttempts;

    public NotificationService(Dispatcher ui)
    {
        _ui = ui;
        _poll.Tick += async (_, _) => await ReadAsync();
    }

    // Newest first.
    public IReadOnlyList<NotificationItem> Items { get; private set; } = Array.Empty<NotificationItem>();
    public int UnreadCount => _unread.Count;
    public NotificationAccess Access { get; private set; }

    public event Action Changed;
    public event Action<NotificationItem> Arrived;

    // Snapshot renders show a filled list without reading the user's notifications.
    public void UseSample(IReadOnlyList<NotificationItem> items)
    {
        Access = NotificationAccess.Allowed;
        Items = items;
        Changed?.Invoke();
    }

    public async void Start()
    {
        try
        {
            _listener = await Task.Run(() => UserNotificationListener.Current);
            var status = await _listener.RequestAccessAsync();
            Access = status == UserNotificationListenerAccessStatus.Allowed ? NotificationAccess.Allowed : NotificationAccess.Denied;
        }
        catch (Exception e)
        {
            Log.Warn($"opening the notification listener failed: {e.Message}");
            Access = NotificationAccess.Unavailable;
            // Right after sign-in the notification service may not be up yet; it is asked again shortly.
            if (++_startAttempts < 12)
                _ = Task.Delay(5000).ContinueWith(_ => _ui.BeginInvoke(Start));
        }
        Changed?.Invoke();
        if (Access != NotificationAccess.Allowed)
            return;
        await ReadAsync();
        // The change event is not delivered to desktop apps on every Windows build, so the list is also polled.
        try
        {
            _listener.NotificationChanged += (_, _) => _ui.BeginInvoke(async () => await ReadAsync());
        }
        catch
        {
        }
        _poll.Start();
    }

    // Asking again after the user switched access on in Settings.
    public void Retry()
    {
        if (Access != NotificationAccess.Allowed)
            Start();
    }

    async Task ReadAsync()
    {
        if (_listener == null || _reading)
            return;
        _reading = true;
        try
        {
            // The toasts are read away from the UI thread and given up after a few seconds: the notification service
            // runs in another process, and a slow answer must never freeze the notch or stop later reads.
            var listener = _listener;
            var items = await Task.Run(async () =>
            {
                var toasts = await listener.GetNotificationsAsync(NotificationKinds.Toast);
                return toasts.Select(ItemOf).Where(i => i != null).ToList();
            }).WaitAsync(ReadLimit);
            _dismissed.IntersectWith(items.Select(i => i.Id));
            items.RemoveAll(i => _dismissed.Contains(i.Id));
            foreach (var item in items)
                item.AppIcon = ShellIcons.ForApp(item.AppId);
            items.Sort((a, b) => b.Time.CompareTo(a.Time));

            var ids = items.Select(i => i.Id).ToHashSet();
            bool changed = ids.Count != _known.Count || !ids.SetEquals(_known);
            var arrived = _first ? new List<NotificationItem>() : items.Where(i => !_known.Contains(i.Id)).ToList();
            _known.Clear();
            _known.UnionWith(ids);
            _unread.IntersectWith(ids);
            foreach (var item in arrived)
                _unread.Add(item.Id);
            _first = false;
            if (!changed)
                return;
            Items = items;
            Changed?.Invoke();
            // The newest of a burst is announced; the others are in the list.
            if (arrived.Count > 0)
                Arrived?.Invoke(arrived.OrderByDescending(i => i.Time).First());
        }
        catch (TimeoutException)
        {
            Log.Warn("the notification service did not answer in time");
        }
        catch (Exception e)
        {
            Log.Warn($"reading notifications failed: {e.Message}");
        }
        finally
        {
            _reading = false;
        }
    }

    static NotificationItem ItemOf(UserNotification toast)
    {
        try
        {
            var binding = toast.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
            var texts = binding?.GetTextElements().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? new List<string>();
            string appId = "", appName = "";
            try
            {
                appId = toast.AppInfo?.AppUserModelId ?? "";
                appName = toast.AppInfo?.DisplayInfo?.DisplayName ?? "";
            }
            catch
            {
            }
            if (string.IsNullOrEmpty(appName))
                appName = appId.Split('!', '\\').LastOrDefault() ?? "";
            return new NotificationItem
            {
                Id = toast.Id,
                AppId = appId,
                AppName = appName,
                Title = texts.ElementAtOrDefault(0) ?? appName,
                Body = string.Join("\n", texts.Skip(1)),
                Time = toast.CreationTime.LocalDateTime,
            };
        }
        catch
        {
            return null;
        }
    }

    public void MarkAllRead()
    {
        if (_unread.Count == 0)
            return;
        _unread.Clear();
        Changed?.Invoke();
    }

    public void Dismiss(NotificationItem item)
    {
        Remove(new[] { item.Id });
        Forget(i => i.Id == item.Id);
    }

    // Windows refuses to clear every toast at once for an app outside the Store (the call fails without a message),
    // so each one is removed by itself.
    public void ClearAll()
    {
        Remove(Items.Select(i => i.Id).ToList());
        Forget(_ => true);
    }

    void Remove(IReadOnlyCollection<uint> ids)
    {
        _dismissed.UnionWith(ids);
        var listener = _listener;
        if (listener == null || ids.Count == 0)
            return;
        _ = Task.Run(() =>
        {
            int failed = 0;
            foreach (var id in ids)
            {
                try
                {
                    listener.RemoveNotification(id);
                }
                catch (Exception e)
                {
                    if (failed++ == 0)
                        Log.Warn($"removing a notification failed: {e.GetType().Name} 0x{e.HResult:X8} {e.Message}");
                }
            }
        });
    }

    void Forget(Func<NotificationItem, bool> match)
    {
        var gone = Items.Where(match).Select(i => i.Id).ToList();
        if (gone.Count == 0)
            return;
        Items = Items.Where(i => !match(i)).ToList();
        _known.ExceptWith(gone);
        _unread.ExceptWith(gone);
        Changed?.Invoke();
    }

    // Brings the sending app forward; toasts' own click actions are not reachable from outside the app.
    public void Open(NotificationItem item)
    {
        if (string.IsNullOrEmpty(item.AppId))
            return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{item.AppId}") { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Warn($"opening {item.AppId} failed: {e.Message}");
        }
    }

    public static void OpenSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:privacy-notifications") { UseShellExecute = true });
        }
        catch
        {
        }
    }

    public void Dispose() => _poll.Stop();
}
