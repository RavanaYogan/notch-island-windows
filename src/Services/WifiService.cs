using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NotchIsland.Core;
using NotchIsland.Interop;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace NotchIsland.Services;

// A network in the control centre's list. Network is null for a saved network seen without a scan.
public sealed record WifiNetwork(string Ssid, int Bars, bool Secured, bool Connected, WiFiAvailableNetwork Network)
{
    public bool IsSavedOnly => Network == null;
}

// NoAccess: Windows keeps nearby networks from desktop apps while their location access is off; the saved networks
// are listed instead.
public enum WifiScanResult { Ok, NoAdapter, NoAccess, Failed }

public enum WifiJoinResult { Joined, NeedsPassword, WrongPassword, Failed }

// Nearby Wi-Fi networks for the control centre's list, and joining one.
public sealed class WifiService
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(8);
    WiFiAdapter _adapter;
    // The access request can stall without ever answering; a stalled one is waited on again instead of asked anew.
    Task<WiFiAccessStatus> _access;

    async Task<WiFiAdapter> AdapterAsync()
    {
        if (_adapter != null)
            return _adapter;
        if (_access == null || _access.IsCompleted)
            _access = Task.Run(() => WiFiAdapter.RequestAccessAsync().AsTask());
        WiFiAccessStatus access;
        try
        {
            access = await _access.WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (TimeoutException)
        {
            throw new UnauthorizedAccessException();
        }
        if (access != WiFiAccessStatus.Allowed)
            throw new UnauthorizedAccessException();
        var adapters = await WiFiAdapter.FindAllAdaptersAsync().AsTask().WaitAsync(Limit);
        _adapter = adapters.FirstOrDefault();
        return _adapter;
    }

    // Every call runs on a background thread, so a stalled system call never holds up the notch.
    public Task<(WifiScanResult Result, IReadOnlyList<WifiNetwork> Networks)> ScanAsync(string connectedName) =>
        Task.Run(() => Scan(connectedName));

    async Task<(WifiScanResult Result, IReadOnlyList<WifiNetwork> Networks)> Scan(string connectedName)
    {
        try
        {
            var adapter = await AdapterAsync();
            if (adapter == null)
                return (WifiScanResult.NoAdapter, Array.Empty<WifiNetwork>());
            try
            {
                await adapter.ScanAsync().AsTask().WaitAsync(Limit);
            }
            catch (Exception e) when (e is not UnauthorizedAccessException)
            {
                // The last report still lists what was seen before.
                Log.Warn($"scanning for Wi-Fi failed: {e.Message}");
            }
            string connected = await ConnectedSsidAsync(adapter) ?? connectedName;
            var networks = adapter.NetworkReport.AvailableNetworks
                .Where(n => !string.IsNullOrWhiteSpace(n.Ssid))
                .GroupBy(n => n.Ssid)
                .Select(g => g.OrderByDescending(n => n.NetworkRssiInDecibelMilliwatts).First())
                .Select(n => new WifiNetwork(n.Ssid, n.SignalBars, IsSecured(n), n.Ssid == connected, n))
                .OrderByDescending(n => n.Connected)
                .ThenByDescending(n => n.Bars)
                .ThenBy(n => n.Ssid, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (networks.Count == 0)
                return (WifiScanResult.NoAccess, SavedNetworks(connectedName));
            return (WifiScanResult.Ok, networks);
        }
        catch (UnauthorizedAccessException)
        {
            return (WifiScanResult.NoAccess, SavedNetworks(connectedName));
        }
        catch (Exception e)
        {
            Log.Warn($"listing Wi-Fi networks failed: {e.Message}");
            return (WifiScanResult.Failed, SavedNetworks(connectedName));
        }
    }

    static IReadOnlyList<WifiNetwork> SavedNetworks(string connectedName)
    {
        try
        {
            return WlanProfiles.Saved()
                .Select(name => new WifiNetwork(name, -1, true, name == connectedName, null))
                .OrderByDescending(n => n.Connected)
                .ThenBy(n => n.Ssid, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception e)
        {
            Log.Warn($"reading saved Wi-Fi networks failed: {e.Message}");
            return Array.Empty<WifiNetwork>();
        }
    }

    static bool IsSecured(WiFiAvailableNetwork network) =>
        network.SecuritySettings?.NetworkAuthenticationType is not (null or NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None);

    static async Task<string> ConnectedSsidAsync(WiFiAdapter adapter)
    {
        try
        {
            var profile = await adapter.NetworkAdapter.GetConnectedProfileAsync().AsTask().WaitAsync(Limit);
            return profile is { IsWlanConnectionProfile: true } ? profile.WlanConnectionProfileDetails?.GetConnectedSsid() : null;
        }
        catch
        {
            return null;
        }
    }

    public Task<WifiJoinResult> JoinAsync(WifiNetwork network, string password) => Task.Run(() => Join(network, password));

    // Without a password Windows uses the network's saved profile; a secured network it has never joined asks for one.
    async Task<WifiJoinResult> Join(WifiNetwork network, string password)
    {
        try
        {
            if (network.IsSavedOnly)
                return WlanProfiles.Connect(network.Ssid) ? WifiJoinResult.Joined : WifiJoinResult.Failed;
            var adapter = await AdapterAsync();
            if (adapter == null)
                return WifiJoinResult.Failed;
            var join = password == null
                ? adapter.ConnectAsync(network.Network, WiFiReconnectionKind.Automatic)
                : adapter.ConnectAsync(network.Network, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });
            var result = await join.AsTask().WaitAsync(TimeSpan.FromSeconds(30));
            return result.ConnectionStatus switch
            {
                WiFiConnectionStatus.Success => WifiJoinResult.Joined,
                WiFiConnectionStatus.InvalidCredential when password == null => WifiJoinResult.NeedsPassword,
                WiFiConnectionStatus.InvalidCredential => WifiJoinResult.WrongPassword,
                _ when password == null && network.Secured => WifiJoinResult.NeedsPassword,
                _ => WifiJoinResult.Failed,
            };
        }
        catch (Exception e)
        {
            Log.Warn($"joining a Wi-Fi network failed: {e.Message}");
            return WifiJoinResult.Failed;
        }
    }

    public void Disconnect() => Task.Run(() =>
    {
        try
        {
            if (_adapter != null)
                _adapter.Disconnect();
            else
                WlanProfiles.Disconnect();
        }
        catch (Exception e)
        {
            Log.Warn($"leaving the Wi-Fi network failed: {e.Message}");
        }
    });
}
