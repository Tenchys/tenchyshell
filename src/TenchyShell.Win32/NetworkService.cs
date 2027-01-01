using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using TenchyShell.Core.Network;
using TenchyShell.Core.Diagnostics;

namespace TenchyShell.Win32;

public sealed class NetworkService : INetworkService
{
    private readonly SemaphoreSlim networkOperationGate = new(1, 1);
    private const uint WlanClientVersion = 2;
    private const int WlanInterfaceInfoListHeaderSize = 8;
    private const int WlanAvailableNetworkIncludeAllAdhocProfiles = 0x00000001;

    private readonly LiveBenchmarkRecorder? benchmarkRecorder;
    private long maximumWifiNetworks;

    public NetworkService(LiveBenchmarkRecorder? benchmarkRecorder = null)
    {
        this.benchmarkRecorder = benchmarkRecorder;
    }

    public NetworkSnapshot GetSnapshot()
    {
        var benchmarkEnabled = benchmarkRecorder?.IsEnabled == true;
        Stopwatch? totalStopwatch = benchmarkEnabled ? Stopwatch.StartNew() : null;
        Stopwatch? interfaceStopwatch = benchmarkEnabled ? Stopwatch.StartNew() : null;
        Stopwatch? wifiStopwatch = null;

        long ethernetCount = 0;
        long wifiCount = 0;
        long vpnCount = 0;
        long unknownCount = 0;
        int rawWifiCount = 0;
        int uniqueWifiCount = 0;

        try
        {
            var rawInterfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(networkInterface => networkInterface.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .ToArray();
            var interfaces = rawInterfaces.Select(CreateInterfaceSnapshot).ToArray();

            foreach (var networkInterface in interfaces)
            {
                switch (networkInterface.Kind)
                {
                    case NetworkInterfaceKind.Ethernet:
                        ethernetCount++;
                        break;
                    case NetworkInterfaceKind.Wifi:
                        wifiCount++;
                        break;
                    case NetworkInterfaceKind.Vpn:
                        vpnCount++;
                        break;
                    default:
                        unknownCount++;
                        break;
                }
            }

            if (benchmarkEnabled && interfaceStopwatch is not null)
            {
                interfaceStopwatch.Stop();
            }

            var operational = interfaces.Any(networkInterface => networkInterface.IsOperational);

            wifiStopwatch = benchmarkEnabled ? Stopwatch.StartNew() : null;
            var wifiResult = GetWifiNetworks();
            if (benchmarkEnabled && wifiStopwatch is not null)
            {
                wifiStopwatch.Stop();
            }
            rawWifiCount = wifiResult.RawCount;
            uniqueWifiCount = wifiResult.Networks.Count;

            if (benchmarkEnabled)
            {
                UpdateMaximum(ref maximumWifiNetworks, uniqueWifiCount);
                totalStopwatch?.Stop();
                var metrics = new NetworkEnumerationMetricsSnapshot(
                    ethernetCount,
                    wifiCount,
                    vpnCount,
                    unknownCount,
                    rawWifiCount,
                    uniqueWifiCount,
                    Interlocked.Read(ref maximumWifiNetworks),
                    totalStopwatch?.Elapsed.TotalMilliseconds ?? 0d,
                    interfaceStopwatch?.Elapsed.TotalMilliseconds ?? 0d,
                    wifiStopwatch?.Elapsed.TotalMilliseconds ?? 0d,
                    false);
                benchmarkRecorder!.RecordNetworkEnumerationMetrics(metrics);
            }

            return new NetworkSnapshot(operational, operational, interfaces, null)
            {
                WifiNetworks = wifiResult.Networks
            };
        }
        catch (Exception exception)
        {
            totalStopwatch?.Stop();
            interfaceStopwatch?.Stop();
            wifiStopwatch?.Stop();
            if (benchmarkEnabled)
            {
                var metrics = new NetworkEnumerationMetricsSnapshot(
                    ethernetCount,
                    wifiCount,
                    vpnCount,
                    unknownCount,
                    rawWifiCount,
                    uniqueWifiCount,
                    Interlocked.Read(ref maximumWifiNetworks),
                    totalStopwatch?.Elapsed.TotalMilliseconds ?? 0d,
                    interfaceStopwatch?.Elapsed.TotalMilliseconds ?? 0d,
                    wifiStopwatch?.Elapsed.TotalMilliseconds ?? 0d,
                    true);
                try
                {
                    benchmarkRecorder!.RecordNetworkEnumerationMetrics(metrics);
                }
                catch
                {
                    // La telemetria opt-in no puede alterar el resultado funcional.
                }
            }
            return new NetworkSnapshot(false, false, Array.Empty<NetworkInterfaceSnapshot>(), exception.Message);
        }
    }

    private static void UpdateMaximum(ref long target, long value)
    {
        while (true)
        {
            var current = Interlocked.Read(ref target);
            if (value <= current || Interlocked.CompareExchange(ref target, value, current) == current)
            {
                return;
            }
        }
    }

    public NetworkOperationResult OpenNativeSettings() => OpenSettings("ms-settings:network");

    public NetworkOperationResult OpenWifiSettings(string? ssid) => OpenSettings("ms-settings:network-wifi");

    public Task<NetworkOperationResult> ConnectWifiAsync(string ssid, CancellationToken cancellationToken = default) =>
        RunNetshAsync(new[] { "wlan", "connect", $"name={ssid}" }, false, cancellationToken);

    public Task<NetworkOperationResult> DisconnectWifiAsync(CancellationToken cancellationToken = default) =>
        RunNetshAsync(new[] { "wlan", "disconnect" }, false, cancellationToken);

    public Task<NetworkOperationResult> SetInterfaceEnabledAsync(string interfaceName, bool enabled, CancellationToken cancellationToken = default) =>
        RunNetshAsync(new[] { "interface", "set", "interface", $"name={interfaceName}", $"admin={(enabled ? "enabled" : "disabled")}" }, true, cancellationToken);

    private static NetworkInterfaceSnapshot CreateInterfaceSnapshot(NetworkInterface networkInterface)
    {
        var addresses = networkInterface.GetIPProperties().UnicastAddresses
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(address => address.Address.ToString())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new NetworkInterfaceSnapshot(
            networkInterface.Id,
            networkInterface.Name,
            MapKind(networkInterface.NetworkInterfaceType, networkInterface.Description),
            networkInterface.OperationalStatus.ToString(),
            networkInterface.Speed,
            networkInterface.OperationalStatus == OperationalStatus.Up)
        {
            IpAddresses = addresses
        };
    }

    private static NetworkOperationResult OpenSettings(string uri)
    {
        var result = WindowsSettingsLauncher.Open(uri);
        return result.Succeeded
            ? NetworkOperationResult.Success()
            : NetworkOperationResult.Failure($"No se pudo abrir la configuración de red: {result.Error}");
    }

    private async Task<NetworkOperationResult> RunNetshAsync(string[] arguments, bool elevated, CancellationToken cancellationToken)
    {
        if (!await networkOperationGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return NetworkOperationResult.Failure("Ya hay una operación de red en curso.");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "netsh.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            if (elevated)
            {
                startInfo.UseShellExecute = true;
                startInfo.Verb = "runas";
                startInfo.CreateNoWindow = true;
                startInfo.RedirectStandardOutput = false;
                startInfo.RedirectStandardError = false;
            }
            foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
            // ShellExecute puede esperar al diálogo de elevación; no debe bloquear el message loop.
            using var process = await Task.Run(() => Process.Start(startInfo), cancellationToken).ConfigureAwait(false);
            if (process is null)
                return NetworkOperationResult.Failure("No se pudo iniciar la operación de red.");
            return await WaitForNetworkExitAsync(async token =>
            {
                await process.WaitForExitAsync(token).ConfigureAwait(false);
                return process.ExitCode;
            }, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            return NetworkOperationResult.Failure($"No se pudo ejecutar la operación de red: {exception.Message}");
        }
        finally
        {
            networkOperationGate.Release();
        }
    }

    internal static async Task<NetworkOperationResult> WaitForNetworkExitAsync(
        Func<CancellationToken, Task<int>> waitForExit,
        TimeSpan deadline,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(deadline);
        try
        {
            var exitCode = await waitForExit(timeout.Token).ConfigureAwait(false);
            return exitCode == 0
                ? NetworkOperationResult.Success()
                : NetworkOperationResult.Failure($"La operación de red terminó con código {exitCode}.");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return NetworkOperationResult.Failure(cancellationToken.IsCancellationRequested
                ? "Se canceló la espera de la operación de red; el proceso podría continuar."
                : "La operación de red excedió el tiempo de espera; el proceso podría continuar.");
        }
    }

    private static (IReadOnlyList<WifiNetworkSnapshot> Networks, int RawCount) GetWifiNetworks()
    {
        var networks = new List<WifiNetworkSnapshot>();
        var result = WlanOpenHandle(WlanClientVersion, IntPtr.Zero, out _, out var clientHandle);
        if (result != 0) return (networks, networks.Count);

        try
        {
            result = WlanEnumInterfaces(clientHandle, IntPtr.Zero, out var interfaceListPointer);
            if (result != 0 || interfaceListPointer == IntPtr.Zero) return (networks, networks.Count);

            try
            {
                var count = Marshal.ReadInt32(interfaceListPointer);
                var itemSize = Marshal.SizeOf<WlanInterfaceInfo>();
                for (var index = 0; index < count; index++)
                {
                    var interfacePointer = IntPtr.Add(interfaceListPointer,
                        WlanInterfaceInfoListHeaderSize + index * itemSize);
                    var wlanInterface = Marshal.PtrToStructure<WlanInterfaceInfo>(interfacePointer);
                    result = WlanGetAvailableNetworkList(
                        clientHandle,
                        ref wlanInterface.InterfaceGuid,
                        WlanAvailableNetworkIncludeAllAdhocProfiles,
                        IntPtr.Zero,
                        out var networkListPointer);
                    if (result != 0 || networkListPointer == IntPtr.Zero) continue;

                    try
                    {
                        var networkCount = Marshal.ReadInt32(networkListPointer);
                        var networkItemSize = Marshal.SizeOf<WlanAvailableNetwork>();
                        for (var networkIndex = 0; networkIndex < networkCount; networkIndex++)
                        {
                            var networkPointer = IntPtr.Add(networkListPointer,
                                WlanInterfaceInfoListHeaderSize + networkIndex * networkItemSize);
                            var network = Marshal.PtrToStructure<WlanAvailableNetwork>(networkPointer);
                            var ssid = network.Ssid.GetText();
                            if (string.IsNullOrWhiteSpace(ssid)) continue;

                            networks.Add(new WifiNetworkSnapshot(
                                ssid,
                                (int)Math.Clamp(network.SignalQuality, 0, 100),
                                network.SecurityEnabledFlag != 0,
                                (network.Flags & 0x00000001) != 0));
                        }
                    }
                    finally
                    {
                        WlanFreeMemory(networkListPointer);
                    }
                }
            }
            finally
            {
                WlanFreeMemory(interfaceListPointer);
            }
        }
        finally
        {
            WlanCloseHandle(clientHandle, IntPtr.Zero);
        }

        var deduplicated = networks
            .GroupBy(network => network.Ssid, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(network => network.SignalQuality).First())
            .OrderByDescending(network => network.IsConnected)
            .ThenByDescending(network => network.SignalQuality)
            .ToArray();
        return (deduplicated, networks.Count);
    }

    private static NetworkInterfaceKind MapKind(NetworkInterfaceType type, string description)
    {
        if (description.Contains("VPN", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("TAP", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("Docker", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("WFP", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("QoS", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("Kernel Debug", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("Teredo", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("IP-HTTPS", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("6to4", StringComparison.OrdinalIgnoreCase))
        {
            return NetworkInterfaceKind.Vpn;
        }

        if (type == NetworkInterfaceType.Wireless80211) return NetworkInterfaceKind.Wifi;
        if (type == NetworkInterfaceType.Ethernet || type == NetworkInterfaceType.GigabitEthernet)
        {
            return NetworkInterfaceKind.Ethernet;
        }

        return NetworkInterfaceKind.Unknown;
    }

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

    [DllImport("wlanapi.dll")]
    private static extern int WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);

    [DllImport("wlanapi.dll")]
    private static extern int WlanGetAvailableNetworkList(IntPtr clientHandle, ref Guid interfaceGuid, int flags, IntPtr reserved, out IntPtr availableNetworkList);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WlanInterfaceInfo
    {
        internal Guid InterfaceGuid;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        internal string InterfaceDescription;

        internal int InterfaceState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlanAvailableNetwork
    {
        internal WlanSsid Ssid;
        internal int BssType;
        internal uint NumberOfBssids;
        internal int NetworkConnectable;
        internal int NotConnectableReason;
        internal uint NumberOfPhyTypes;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        internal int[]? PhyTypes;

        internal int MorePhyTypes;
        internal uint SignalQuality;
        internal int SecurityEnabledFlag;
        internal int DefaultAuthAlgorithm;
        internal int DefaultCipherAlgorithm;
        internal uint Flags;
        internal uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlanSsid
    {
        internal uint Length;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        internal byte[]? Bytes;

        internal string GetText()
        {
            if (Bytes is null || Length == 0) return string.Empty;
            return System.Text.Encoding.UTF8.GetString(Bytes, 0, (int)Math.Min(Length, (uint)Bytes.Length));
        }
    }
}
