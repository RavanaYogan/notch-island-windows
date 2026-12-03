using System;
using System.IO;

namespace NotchIsland.Core;

// A tiny log in %LOCALAPPDATA%\notch-island\notch-island.log, trimmed when it grows past 512 KB.
public static class Log
{
    static readonly object Gate = new();
    static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "notch-island", "notch-island.log");

    public static void Warn(string message) => Write("warn", message);
    public static void Info(string message) => Write("info", message);

    static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 512 * 1024)
                    info.Delete();
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never take the notch down.
        }
        System.Diagnostics.Debug.WriteLine($"Notch Island [{level}]: {message}");
    }
}
