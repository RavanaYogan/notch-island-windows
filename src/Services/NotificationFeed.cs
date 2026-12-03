using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace NotchIsland.Services;

public sealed class NotificationItem
{
    public uint Id { get; init; }
    public string AppName { get; init; } = "";
    public string AppId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public ImageSource AppIcon { get; init; }
    public DateTime Time { get; init; } = DateTime.Now;
    public bool IsCritical { get; init; }
}

// STUB: replaced by the notifications module. Newest first.
public sealed class NotificationFeed : IDisposable
{
    public IReadOnlyList<NotificationItem> Items => Array.Empty<NotificationItem>();
    public int UnreadCount => 0;
    public event Action Changed;
    public event Action<NotificationItem> Arrived;
    public void Start() { }
    public void AcknowledgeAll() { }
    public void ClearAll() { }
    public void Dismiss(NotificationItem item) { }
    public void Activate(NotificationItem item) { }
    public void Dispose() { }
    void Silence() { Changed?.Invoke(); Arrived?.Invoke(null); }
}
