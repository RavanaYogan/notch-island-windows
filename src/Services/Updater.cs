using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NotchIsland.Core;

namespace NotchIsland.Services;

// Installs a newer release in place when the user presses Update, without a trip to the release page.
//
// 1. This copy downloads the zip for this PC into %LOCALAPPDATA%\notch-island\update, checks its SHA-256 against the one
//    GitHub lists for that file (a broken or changed download is thrown away), and unpacks it next to it.
// 2. It starts the new NotchIsland.exe from there with --apply-update and quits. A running program cannot replace its
//    own files, so the new copy does the swap once this one has gone: the install folder is renamed to "<folder>.old",
//    the new files are copied into a fresh folder of the same name, and the notch starts again from it. If anything
//    fails on the way, the old folder is put back and started.
// 3. The new copy, started with --updated, removes the old folder and the download a few seconds later.
//
// The install folder (normally %LOCALAPPDATA%\Programs\NotchIsland) belongs to the user, so no admin prompt is needed;
// settings live in %APPDATA%\notch-island and are not touched. Where the folder cannot be written to, the notch
// offers the release page instead.
public static class Updater
{
    public const string ApplyArg = "--apply-update";
    public const string UpdatedArg = "--updated";
    const string ExeName = "NotchIsland.exe";

    static readonly string UpdateRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "notch-island", "update");

    static string InstallDirectory => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    // An installed release build whose folder this user can write to.
    public static bool CanInstallHere
    {
        get
        {
#if DEBUG
            return false;
#else
            try
            {
                if (!File.Exists(Path.Combine(InstallDirectory, ExeName)))
                    return false;
                string probe = Path.Combine(InstallDirectory, $".write-test-{Environment.ProcessId}");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
#endif
        }
    }

    // Downloads, checks and unpacks the release, then starts the new copy to swap it in. True when the new copy is on
    // its way and this one should quit now. progress gets 0 to 1 while downloading.
    public static async Task<bool> InstallAsync(UpdateInfo info, IProgress<double> progress, CancellationToken cancel = default)
    {
        if (!info.CanInstall)
            return false;
        Directory.CreateDirectory(UpdateRoot);
        string zip = Path.Combine(UpdateRoot, $"NotchIsland-{info.Version}.zip");
        string staged = Path.Combine(UpdateRoot, info.Version);
        try
        {
            await DownloadAsync(info.ZipUrl, zip, info.Sha256, progress, cancel);
            if (Directory.Exists(staged))
                Directory.Delete(staged, recursive: true);
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, staged), cancel);
            string exe = Path.Combine(staged, ExeName);
            string version = FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "";
            if (version != info.Version && !version.StartsWith(info.Version + "+", StringComparison.Ordinal))
                throw new InvalidDataException($"the zip holds version {version}, not {info.Version}");
            Log.Info($"update {info.Version}: downloaded and checked, handing over to the new copy");
            Process.Start(new ProcessStartInfo(exe)
            {
                ArgumentList = { ApplyArg, InstallDirectory, Environment.ProcessId.ToString() },
                UseShellExecute = false,
                WorkingDirectory = staged,
            });
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"update {info.Version} failed: {e.GetBaseException().Message}");
            TryDelete(zip);
            TryDeleteDirectory(staged);
            throw;
        }
    }

    static async Task DownloadAsync(string url, string file, string sha256, IProgress<double> progress, CancellationToken cancel)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NotchIsland", UpdateService.Current.ToString()));
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? -1;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(cancel))
        await using (var target = File.Create(file))
        {
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                hash.AppendData(buffer, 0, read);
                done += read;
                if (total > 0)
                    progress?.Report((double)done / total);
            }
        }
        string actual = Convert.ToHexString(hash.GetHashAndReset());
        if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("the download does not match the checksum GitHub lists for it");
    }

    // Step 2, in the new copy: NotchIsland.exe --apply-update <install folder> <old process id>. Runs without a window
    // and ends by starting the notch from the install folder, new or (if the swap failed) old.
    public static void Apply(string[] args)
    {
        string install = args.Length > 1 ? Path.TrimEndingDirectorySeparator(args[1]) : "";
        int.TryParse(args.Length > 2 ? args[2] : "", out int oldPid);
        string staged = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string backup = install + ".old";
        if (install.Length == 0 || !Directory.Exists(install) || string.Equals(install, staged, StringComparison.OrdinalIgnoreCase))
        {
            Log.Warn($"update: nothing to apply to '{install}'");
            return;
        }
        try
        {
            using var old = Process.GetProcessById(oldPid);
            if (!old.WaitForExit(30000))
            {
                Log.Warn("update: the running notch did not quit; the update waits for next time");
                return;
            }
        }
        catch (ArgumentException)
        {
            // Already gone.
        }

        bool moved = false;
        try
        {
            TryDeleteDirectory(backup);
            // A virus scanner or the old process's last handles can hold the folder for a moment.
            Retry(() => Directory.Move(install, backup));
            moved = true;
            CopyDirectory(staged, install);
            Log.Info($"update: installed {UpdateService.Current} into {install}");
            Start(Path.Combine(install, ExeName), UpdatedArg, staged, backup);
        }
        catch (Exception e)
        {
            Log.Warn($"update: swapping in the new files failed ({e.GetBaseException().Message}); putting the old ones back");
            if (moved)
            {
                try
                {
                    TryDeleteDirectory(install);
                    Retry(() => Directory.Move(backup, install));
                }
                catch (Exception again)
                {
                    Log.Warn($"update: putting the old files back failed: {again.GetBaseException().Message}");
                }
            }
            Start(Path.Combine(install, ExeName));
        }
    }

    // Step 3, in the updated notch: the old folder and the download go once the copy that swapped them in has quit.
    public static void CleanUp(string[] args)
    {
        int at = Array.IndexOf(args, UpdatedArg);
        if (at < 0)
            return;
        string staged = at + 1 < args.Length ? args[at + 1] : null;
        string backup = at + 2 < args.Length ? args[at + 2] : null;
        Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                bool clean = true;
                // Only folders the updater itself made are removed.
                if (backup != null && backup.EndsWith(".old", StringComparison.OrdinalIgnoreCase))
                    clean &= TryDeleteDirectory(backup);
                if (staged != null && staged.StartsWith(UpdateRoot, StringComparison.OrdinalIgnoreCase))
                    clean &= TryDeleteDirectory(UpdateRoot);
                if (clean)
                    return;
            }
        });
    }

    static void Start(string exe, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
            foreach (string arg in args)
                start.ArgumentList.Add(arg);
            Process.Start(start);
        }
        catch (Exception e)
        {
            Log.Warn($"update: starting {exe} failed: {e.Message}");
        }
    }

    static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }

    static void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(500);
            }
            catch (UnauthorizedAccessException) when (attempt < 10)
            {
                Thread.Sleep(500);
            }
        }
    }

    static bool TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch
        {
        }
    }
}
