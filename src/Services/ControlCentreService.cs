using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;
using NotchIsland.Core;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace NotchIsland.Services;

// The quick switches behind the control centre: Wi-Fi and Bluetooth radios, the network name, the Windows dark
// mode, and lock, sleep, restart and shut down.
public sealed class ControlCentreService
{
    const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    readonly Dispatcher _ui;
    Radio _wifi, _bluetooth;
    Radio[] _radios = Array.Empty<Radio>();
    // The radios that were on when airplane mode came on, switched back on when it goes off.
    Radio[] _beforeAirplane = Array.Empty<Radio>();

    public ControlCentreService(Dispatcher ui) => _ui = ui;

    public bool HasWifi => _wifi != null;
    public bool HasBluetooth => _bluetooth != null;
    public bool WifiOn => _wifi?.State == RadioState.On;
    public bool BluetoothOn => _bluetooth?.State == RadioState.On;
    public bool HasRadios => _radios.Length > 0;
    // Airplane mode, as Windows shows it: every radio off.
    public bool AirplaneOn => _radios.Length > 0 && _radios.All(r => r.State != RadioState.On);
    public string NetworkName { get; private set; } = "";
    public bool DarkMode => !ReadLight("AppsUseLightTheme");

    // Raised on the UI thread when a radio, the network or the theme changes.
    public event Action Changed;

    public async void Start()
    {
        try
        {
            if (await Radio.RequestAccessAsync() == RadioAccessStatus.Allowed)
            {
                var radios = await Radio.GetRadiosAsync();
                _radios = radios.ToArray();
                _wifi = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
                _bluetooth = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
                foreach (var radio in _radios)
                    radio.StateChanged += (_, _) => Raise();
            }
        }
        catch (Exception e)
        {
            Log.Warn($"opening the radios failed: {e.Message}");
        }
        NetworkInformation.NetworkStatusChanged += _ => Raise();
        SystemEvents.UserPreferenceChanged += (_, _) => Raise();
        Raise();
    }

    // The network name comes from the network list and WLAN services, which can take many seconds to answer around a
    // network change, a VPN or waking up - and this runs on every theme or setting broadcast too. Read on the UI
    // thread, a slow answer froze the whole notch. Now it is read on a worker with a time limit, one read at a time;
    // a read that is still going is shared rather than started again, and the old name stays until a new one comes.
    static readonly TimeSpan NetworkNameLimit = TimeSpan.FromSeconds(3);
    Task<string> _networkRead;

    void Raise() => _ui.BeginInvoke(async () =>
    {
        if (_networkRead == null || _networkRead.IsCompleted)
            _networkRead = Task.Run(ReadNetworkName);
        try
        {
            NetworkName = await _networkRead.WaitAsync(NetworkNameLimit);
        }
        catch (TimeoutException)
        {
            Log.Warn("reading the network name took too long");
        }
        Changed?.Invoke();
    });

    static string ReadNetworkName()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile == null)
                return "";
            if (profile.IsWlanConnectionProfile)
                return profile.WlanConnectionProfileDetails?.GetConnectedSsid() ?? profile.ProfileName;
            return profile.ProfileName ?? "";
        }
        catch
        {
            return "";
        }
    }

    public async Task SetAirplane(bool on)
    {
        if (on)
        {
            _beforeAirplane = _radios.Where(r => r.State == RadioState.On).ToArray();
            foreach (var radio in _beforeAirplane)
                await SetRadio(radio, false);
        }
        else
        {
            var back = _beforeAirplane.Length > 0 ? _beforeAirplane : _radios;
            _beforeAirplane = Array.Empty<Radio>();
            foreach (var radio in back)
                await SetRadio(radio, true);
        }
    }

    public Task SetWifi(bool on) => SetRadio(_wifi, on);
    public Task SetBluetooth(bool on) => SetRadio(_bluetooth, on);

    async Task SetRadio(Radio radio, bool on)
    {
        if (radio == null)
            return;
        try
        {
            await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
        }
        catch (Exception e)
        {
            Log.Warn($"switching {radio.Kind} failed: {e.Message}");
        }
        Raise();
    }

    // Dark mode switches apps and the taskbar together, then tells every window the theme changed.
    public void SetDarkMode(bool dark)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PersonalizeKey);
            key.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            SendMessageTimeout(new IntPtr(0xffff), 0x001A, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 1000, out _);
        }
        catch (Exception e)
        {
            Log.Warn($"switching dark mode failed: {e.Message}");
        }
        Raise();
    }

    static bool ReadLight(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue(name) is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    public static void Lock() => LockWorkStation();

    public static void Sleep() => SetSuspendState(false, false, false);

    public static void Restart() => Run("shutdown.exe", "/r /t 0");

    public static void ShutDown() => Run("shutdown.exe", "/s /t 0");

    public static void OpenSettings(string page = "") => Run("explorer.exe", $"ms-settings:{page}");

    static void Run(string file, string arguments)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true, CreateNoWindow = true });
        }
        catch (Exception e)
        {
            Log.Warn($"running {file} failed: {e.Message}");
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wParam, string lParam, int flags, int timeout, out IntPtr result);

    [DllImport("user32.dll")]
    static extern bool LockWorkStation();

    [DllImport("powrprof.dll")]
    static extern bool SetSuspendState(bool hibernate, bool force, bool disableWakeEvents);
}
