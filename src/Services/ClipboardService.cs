using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NotchIsland.Core;
using NotchIsland.Interop;

namespace NotchIsland.Services;

public enum ClipKind { Text, Link, Image, Files }

public sealed class ClipItem
{
    public ClipKind Kind { get; init; }
    public string Text { get; init; } = "";
    public BitmapSource Image { get; init; }

    // The full-size picture, kept PNG-compressed: a screenshot is several times smaller that way than as raw pixels,
    // which sit outside the .NET heap and stay until the next collection. It is decoded only to paste it back.
    public byte[] FullPng { get; set; }

    public BitmapSource Full
    {
        get => FullPng == null ? null : Decode(FullPng);
        init => FullPng = value == null ? null : Encode(value);
    }

    static byte[] Encode(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    static BitmapSource Decode(byte[] png)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }
    public IReadOnlyList<string> Files { get; init; } = Array.Empty<string>();
    public string SourceApp { get; init; } = "";
    public ImageSource SourceIcon { get; init; }
    public DateTime Time { get; set; } = DateTime.Now;
}

// A history of what was copied: text, links, pictures and files, newest first. It lives in memory only and is
// gone when the app quits. Anything a password manager marks as private is never recorded.
public sealed class ClipboardService
{
    const int MaxItems = 40;
    const int ThumbnailHeight = 160;
    const int FullImagesKept = 8;

    readonly Dispatcher _ui;
    readonly List<ClipItem> _items = new();
    readonly Dictionary<string, (string Name, ImageSource Icon)> _apps = new(StringComparer.OrdinalIgnoreCase);
    int _ignoreUpdates;
    int _reads;

    public ClipboardService(Dispatcher ui) => _ui = ui;

    public IReadOnlyList<ClipItem> Items => _items;
    public event Action Changed;

    // Called by the window for every WM_CLIPBOARDUPDATE. The read runs on its own thread: the copying app hands
    // the data over when asked, and an app that is busy or hung would otherwise freeze the notch. It also waits a
    // moment first, as the copying app often still holds the clipboard open when the message arrives.
    public void OnClipboardUpdate()
    {
        if (_ignoreUpdates > 0)
        {
            _ignoreUpdates--;
            return;
        }
        var source = SourceOfForeground();
        int read = ++_reads;
        var reader = new System.Threading.Thread(() =>
        {
            System.Threading.Thread.Sleep(60);
            // A newer copy already followed; only the latest is read.
            if (read != System.Threading.Volatile.Read(ref _reads))
                return;
            ClipItem item = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    item = Read();
                    break;
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    System.Threading.Thread.Sleep(40);
                }
                catch (Exception e)
                {
                    Log.Warn($"reading the clipboard failed: {e.Message}");
                    return;
                }
            }
            if (item != null)
                _ui.BeginInvoke(() => Add(item, source));
        })
        { IsBackground = true, Name = "clipboard reader" };
        reader.SetApartmentState(System.Threading.ApartmentState.STA);
        reader.Start();
    }

    // Runs on the reader thread; everything it returns is frozen so the UI thread can use it.
    static ClipItem Read()
    {
        var data = Clipboard.GetDataObject();
        if (data == null || IsPrivate(data))
            return null;
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            return new ClipItem { Kind = ClipKind.Files, Files = files, Text = string.Join("\n", files.Select(Path.GetFileName)) };
        if (Clipboard.ContainsImage() && Clipboard.GetImage() is BitmapSource image)
        {
            // Screenshots often arrive with an empty alpha channel; dropping alpha keeps them visible.
            var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            opaque.Freeze();
            return new ClipItem { Kind = ClipKind.Image, Image = Thumbnail(opaque), Full = opaque, Text = $"{image.PixelWidth} × {image.PixelHeight}" };
        }
        if (Clipboard.ContainsText())
        {
            string text = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text))
                return null;
            return new ClipItem { Kind = IsLink(text) ? ClipKind.Link : ClipKind.Text, Text = text };
        }
        return null;
    }

    void Add(ClipItem item, (string Name, ImageSource Icon) source)
    {
        item = new ClipItem
        {
            Kind = item.Kind,
            Text = item.Text,
            Image = item.Image,
            Files = item.Files,
            FullPng = item.FullPng,
            SourceApp = source.Name,
            SourceIcon = source.Icon,
        };
        // Copying the same thing again moves it to the top instead of repeating it.
        _items.RemoveAll(existing => existing.Kind == item.Kind && existing.Kind != ClipKind.Image && existing.Text == item.Text);
        _items.Insert(0, item);
        if (_items.Count > MaxItems)
            _items.RemoveRange(MaxItems, _items.Count - MaxItems);
        // Full-size pictures are kept for the latest few only; older ones paste back at thumbnail size.
        foreach (var old in _items.Where(i => i.Kind == ClipKind.Image).Skip(FullImagesKept))
            old.FullPng = null;
        Changed?.Invoke();
    }

    // Password managers mark secrets so clipboard history tools leave them out.
    static bool IsPrivate(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing"))
                return true;
            foreach (var format in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            {
                if (data.GetDataPresent(format) && data.GetData(format) is MemoryStream stream && stream.Length >= 4)
                {
                    var bytes = stream.ToArray();
                    if (BitConverter.ToInt32(bytes, 0) == 0)
                        return true;
                }
            }
        }
        catch
        {
        }
        return false;
    }

    static bool IsLink(string text)
    {
        text = text.Trim();
        if (text.Contains(' ') || text.Contains('\n'))
            return false;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return uri.Scheme is "http" or "https" or "ftp" or "mailto";
        return text.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && text.Contains('.', StringComparison.Ordinal);
    }

    static BitmapSource Thumbnail(BitmapSource image)
    {
        BitmapSource result = image;
        if (image.PixelHeight > ThumbnailHeight)
        {
            double scale = (double)ThumbnailHeight / image.PixelHeight;
            result = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        }
        var frozen = new WriteableBitmap(result);
        frozen.Freeze();
        return frozen;
    }

    (string Name, ImageSource Icon) SourceOfForeground()
    {
        try
        {
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint pid);
            using var process = Process.GetProcessById((int)pid);
            string path = process.MainModule?.FileName;
            if (path == null)
                return ("", null);
            if (_apps.TryGetValue(path, out var known))
                return known;
            string name = FileVersionInfo.GetVersionInfo(path).FileDescription;
            if (string.IsNullOrWhiteSpace(name))
                name = Path.GetFileNameWithoutExtension(path);
            ImageSource icon = null;
            using (var drawing = System.Drawing.Icon.ExtractAssociatedIcon(path))
            {
                if (drawing != null)
                {
                    var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(drawing.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    icon = source;
                }
            }
            return _apps[path] = (name, icon);
        }
        catch
        {
            return ("", null);
        }
    }

    // Puts an item back on the clipboard, ready to paste; it moves to the top of the history.
    public bool CopyBack(ClipItem item)
    {
        try
        {
            _ignoreUpdates++;
            switch (item.Kind)
            {
                case ClipKind.Files:
                    var list = new StringCollection();
                    list.AddRange(item.Files.ToArray());
                    Clipboard.SetFileDropList(list);
                    break;
                case ClipKind.Image:
                    Clipboard.SetImage(item.Full ?? item.Image);
                    break;
                default:
                    Clipboard.SetText(item.Text);
                    break;
            }
            _items.Remove(item);
            item.Time = DateTime.Now;
            _items.Insert(0, item);
            Changed?.Invoke();
            return true;
        }
        catch (Exception e)
        {
            _ignoreUpdates = 0;
            Log.Warn($"copying back failed: {e.Message}");
            return false;
        }
    }

    // Demo mode fills the history with samples instead of reading the real clipboard.
    public void AddSample(ClipItem item)
    {
        _items.Insert(0, item);
        Changed?.Invoke();
    }

    public void Remove(ClipItem item)
    {
        if (_items.Remove(item))
            Changed?.Invoke();
    }

    public void Clear()
    {
        if (_items.Count == 0)
            return;
        _items.Clear();
        Changed?.Invoke();
    }
}
