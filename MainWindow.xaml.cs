using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using LibreHardwareMonitor.Hardware;
using ColorConversionCodes = OpenCvSharp.ColorConversionCodes;
using Cv2 = OpenCvSharp.Cv2;
using Mat = OpenCvSharp.Mat;
using OpenCVException = OpenCvSharp.OpenCVException;
using VideoCapture = OpenCvSharp.VideoCapture;
using VideoCaptureAPIs = OpenCvSharp.VideoCaptureAPIs;
using VideoCaptureProperties = OpenCvSharp.VideoCaptureProperties;

namespace PCMonitoring;

public partial class MainWindow : Window
{
    private const double GpuTemperatureMaximum = 100;
    private const double CpuTemperatureWarningThreshold = 80;
    private const double GpuTemperatureWarningThreshold = 85;
    private const int NetworkSpeedGraphSampleCount = 60;
    private static readonly byte[] ProfilePasswordEntropy =
        Encoding.UTF8.GetBytes("PCMonitoring.Profile.Password.v1");
    private static readonly JsonSerializerOptions AssistantTelemetryJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    private static string AssistantTelemetryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PCMonitoring",
        "assistant-telemetry.json");
    private static readonly TimeSpan StorageRefreshInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WifiDevicesRefreshInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SignalTraceRefreshInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan NetwatchRefreshInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SecurityStatusRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SystemIntegrityRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly Regex ArpEntryPattern = new(
        @"^\s*(?<ip>(?:\d{1,3}\.){3}\d{1,3})\s+(?<mac>(?:[0-9a-f]{2}-){5}[0-9a-f]{2})\s+",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer warningTestTimer;
    private List<LayoutProfile> layoutProfiles = new();
    private readonly Dictionary<string, StorageBarRow> storageBars =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FanControlEntry> softwareControlledFans =
        new(StringComparer.Ordinal);
    private List<FanControlEntry> supportedFanControls = new();
    private bool isRefreshingFanControls;
    private bool fanControlOptionsInitialized;
    private readonly Computer computer = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMotherboardEnabled = true
    };
    private Border? draggedCard;
    private Point dragStart;
    private Point cardStartPosition;
    private bool isDragging;
    private double? gpuTemperatureMinimum;
    private double? gpuTemperatureMaximum;
    private DateTime nextStorageRefresh = DateTime.MinValue;
    private DateTime nextWifiDevicesRefresh = DateTime.MinValue;
    private DateTime nextSignalTraceRefresh = DateTime.MinValue;
    private DateTime nextNetwatchRefresh = DateTime.MinValue;
    private DateTime nextSecurityStatusRefresh = DateTime.MinValue;
    private DateTime nextSystemIntegrityRefresh = DateTime.MinValue;
    private HttpClient? routerHttpClient;
    private Uri? routerSoapEndpoint;
    private string? routerSessionHost;
    private string? routerSessionUsername;
    private bool routerLoggedIn;
    private bool routerRefreshInProgress;
    private bool securityStatusRefreshInProgress;
    private bool signalTraceRefreshInProgress;
    private bool netwatchRefreshInProgress;
    private bool systemIntegrityRefreshInProgress;
    private bool defenderScanInProgress;
    private CancellationTokenSource? webcamPreviewCancellation;
    private CancellationTokenSource? incomingPingMonitorCancellation;
    private int webcamRequestedCameraIndex;
    private readonly Dictionary<string, NetworkSample> networkSamples =
        new(StringComparer.Ordinal);
    private readonly List<double> wifiDownloadSamples = new();
    private readonly List<double> wifiUploadSamples = new();
    private readonly List<double> ethernetDownloadSamples = new();
    private readonly List<double> ethernetUploadSamples = new();
    private double? wifiDownloadBitsPerSecond;
    private double? wifiUploadBitsPerSecond;
    private double? ethernetDownloadBitsPerSecond;
    private double? ethernetUploadBitsPerSecond;
    private readonly ConcurrentQueue<IPAddress> pendingIncomingPingSources = new();
    private readonly HashSet<string> observedIncomingPingSources =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IncomingPingAlert> incomingPingAlerts = new();
    private readonly HashSet<string> observedNetworkAddresses =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> newNetworkDeviceDetails =
        new(StringComparer.OrdinalIgnoreCase);
    private bool networkDeviceBaselineEstablished;
    private bool warningTestActive;
    private float? latestCpuTemperature;
    private string? latestCpuTemperatureWarningLabel;
    private double? latestCpuTemperatureWarningThreshold;
    private float? latestGpuTemperature;
    private bool taskManagerPaused;
    private bool taskManagerHistoryVisible;
    private DateTime nextTaskManagerHistoryCapture = DateTime.MinValue;
    private readonly List<string> taskManagerHistory = new();
    private readonly List<string> suspiciousProcessWarnings = new();
    private readonly HashSet<string> alertedWarningKeys =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> dismissedWarningKeys =
        new(StringComparer.Ordinal);
    private readonly DispatcherTimer warningPopupTimer = new()
    {
        Interval = TimeSpan.FromSeconds(8)
    };
    private readonly DispatcherTimer warningPopupPulseTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(450)
    };
    private string? lastWarningPopupText;
    private string? currentWarningKey;
    private bool warningPulseBright;
    private bool warningThemeActive;
    private Brush? warningOriginalBackground;
    private object? warningOriginalAccentBrush;
    private object? warningOriginalAccentColor;
    private object? warningOriginalCardBackgroundBrush;
    private object? warningOriginalHeaderBrush;
    private static readonly HashSet<string> SuspiciousProcessNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "mimikatz",
            "procdump",
            "psexec",
            "psexec64",
            "pwdump",
            "lazagne",
            "nanodump",
            "rubeus",
            "kekeo",
            "bloodhound",
            "sharphound",
            "cobaltstrike",
            "beacon"
        };

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysicalMemory;
        public ulong AvailablePhysicalMemory;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern uint GetExtendedTcpTable(
        IntPtr tcpTable,
        ref int bufferSize,
        [MarshalAs(UnmanagedType.Bool)] bool sort,
        int addressFamily,
        int tableClass,
        uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddress;
        public uint LocalPort;
        public uint RemoteAddress;
        public uint RemotePort;
        public uint OwningProcessId;
    }

    private sealed class StorageBarRow
    {
        public StorageBarRow(StackPanel container, TextBlock label, ProgressBar bar)
        {
            Container = container;
            Label = label;
            Bar = bar;
        }

        public StackPanel Container { get; }
        public TextBlock Label { get; }
        public ProgressBar Bar { get; }
    }

    private sealed record FanControlEntry(
        string Id,
        string DisplayName,
        IControl Control);

    private sealed record CpuTemperatureReading(
        ISensor Sensor,
        string DisplayLabel,
        string? WarningLabel,
        double? WarningThreshold);

    private sealed class NetworkSample
    {
        public NetworkSample(long bytesReceived, long bytesSent, DateTime sampledAt)
        {
            BytesReceived = bytesReceived;
            BytesSent = bytesSent;
            SampledAt = sampledAt;
        }

        public long BytesReceived { get; }
        public long BytesSent { get; }
        public DateTime SampledAt { get; }
    }

    private sealed record AssistantTelemetry(
        DateTime SampledAtUtc,
        float? CpuTemperatureCelsius,
        float? GpuTemperatureCelsius,
        double? WifiDownloadBitsPerSecond,
        double? WifiUploadBitsPerSecond,
        double? EthernetDownloadBitsPerSecond,
        double? EthernetUploadBitsPerSecond);

    private sealed record SignalTraceSnapshot(
        string NetworkName,
        int? SignalPercent,
        string? GatewayAddress,
        double? AverageLatencyMilliseconds,
        int? PacketLossPercent,
        string? ErrorMessage);

    private sealed record NetwatchConnection(
        string ProcessName,
        uint ProcessId,
        string LocalEndpoint,
        string RemoteEndpoint,
        string State);

    private sealed record NetwatchSnapshot(
        int TotalConnections,
        IReadOnlyList<NetwatchConnection> Connections);

    private sealed record IncomingPingAlert(
        string Address,
        string Classification,
        DateTime FirstSeen);

    private sealed record WarningItem(
        string Key,
        string Text);

    private sealed class LayoutProfile
    {
        public string Name { get; set; } = string.Empty;
        public string Theme { get; set; } = "Cyan";
        public double CardSizePercent { get; set; } = 100;
        public Dictionary<string, CardPosition> CardPositions { get; set; } = new();
        public string RouterAddress { get; set; } = string.Empty;
        public string RouterUsername { get; set; } = string.Empty;
        public string? ProtectedRouterPassword { get; set; }
    }

    private sealed class CardPosition
    {
        public double Left { get; set; }
        public double Top { get; set; }
    }

    public MainWindow()
    {
        timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += UpdateStats;
        warningTestTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        warningTestTimer.Tick += WarningTestTimer_Tick;
        warningPopupTimer.Tick += WarningPopupTimer_Tick;
        warningPopupPulseTimer.Tick += WarningPopupPulseTimer_Tick;

        InitializeComponent();
        LoadProfileList();
        Closed += MainWindow_Closed;
        WebcamCameraComboBox.SelectedIndex = 0;
        webcamRequestedCameraIndex = 0;
        RouterAddressTextBox.Text = GetWifiGatewayAddress() ?? string.Empty;
        UpdateCardVisibility();
        AttachCardDragging(CpuCard);
        AttachCardDragging(GpuCard);
        AttachCardDragging(RamCard);
        AttachCardDragging(SystemCard);
        AttachCardDragging(NetworkCard);
        AttachCardDragging(WifiDevicesCard);
        AttachCardDragging(FanCard);
        AttachCardDragging(WarningCard);
        AttachCardDragging(SecurityCard);
        AttachCardDragging(ThreatScanCard);
        AttachCardDragging(WebcamCard);
        AttachCardDragging(ThermalMapCard);
        AttachCardDragging(SignalTraceCard);
        AttachCardDragging(NetwatchCard);
        AttachCardDragging(SystemIntegrityCard);
        AttachCardDragging(TaskManagerCard);

        CpuTemperatureText.Text = "CPU Temp: --°C";
        CpuLoadText.Text = "CPU Load: --%";
        CpuLoadBar.IsIndeterminate = true;
        GpuTempText.Text = "GPU Temp: --°C";
        GpuLoadText.Text = "GPU Load: --%";
        FanSpeedsText.Text = "Searching for fan sensors...";
        WarningsText.Text = "No active warnings.";
        WindowsSecurityStatusText.Text = "Loading Windows security status...";
        DefenderScanStatusText.Text =
            "Run an on-demand Microsoft Defender quick or full scan.";
        WebcamStatusText.Text =
            "Camera is off. Press Start to show a live preview.";
        SignalTraceNetworkText.Text = "Checking Wi-Fi signal...";
        SignalTraceDetailsText.Text = "Measuring gateway response...";
        NetwatchSummaryText.Text = "Reading active connections...";
        NetwatchConnectionsText.Text = "Loading IPv4 TCP connections...";
        NetwatchPingAlertText.Text = "Inbound ping monitor starting...";
        SystemIntegrityStatusText.Text =
            "Checking Secure Boot, TPM, UAC, and drive encryption...";
        UpdateClock();
        WifiAdapterText.Text = "Wi-Fi: --";
        WifiStatsText.Text = "Link -- | Down -- | Up --";
        EthernetAdapterText.Text = "Ethernet: --";
        EthernetStatsText.Text = "Link -- | Down -- | Up --";
        WifiDevicesStatusText.Text =
            "Device list uses the local Wi-Fi/Ethernet cache; router sign-in is optional.";
        RamUsageText.Text = "Total System RAM: --";
        SystemRamUsageText.Text = "System RAM Usage: --";
        AppRamText.Text = "App RAM: --";
        UpTimeText.Text = "Uptime: --";

        computer.Open();
        UpdateStats(this, EventArgs.Empty);
        timer.Start();
        StartIncomingPingMonitor();
    }

    private void UpdateSystemMemory()
    {
        MemoryStatusEx memoryStatus = new()
        {
            Length = (uint)Marshal.SizeOf<MemoryStatusEx>()
        };

        if (!GlobalMemoryStatusEx(ref memoryStatus))
        {
            int errorCode = Marshal.GetLastWin32Error();
            RamUsageText.Text =
                $"Total System RAM: unavailable (error {errorCode})";
            SystemRamUsageText.Text =
                $"System RAM Usage: unavailable (error {errorCode})";
            return;
        }

        const double bytesPerGigabyte = 1024d * 1024d * 1024d;
        double totalGigabytes = memoryStatus.TotalPhysicalMemory / bytesPerGigabyte;
        ulong usedBytes = memoryStatus.TotalPhysicalMemory >
            memoryStatus.AvailablePhysicalMemory
            ? memoryStatus.TotalPhysicalMemory - memoryStatus.AvailablePhysicalMemory
            : 0;
        double usedGigabytes = usedBytes / bytesPerGigabyte;

        RamUsageText.Text = $"Total System RAM: {totalGigabytes:F1} GB";
        SystemRamUsageText.Text =
            $"System RAM Usage: {usedGigabytes:F1} GB ({memoryStatus.MemoryLoad}%)";
    }

    private async Task RefreshWindowsSecurityStatusAsync()
    {
        if (securityStatusRefreshInProgress)
            return;

        securityStatusRefreshInProgress = true;
        try
        {
            WindowsSecurityStatusText.Text =
                await Task.Run(ReadWindowsSecurityStatus);
        }
        finally
        {
            securityStatusRefreshInProgress = false;
        }
    }

    private async void RunDefenderQuickScan_Click(
        object sender,
        RoutedEventArgs e)
    {
        await RunDefenderScanAsync("QuickScan", "quick");
    }

    private async void RunDefenderFullScan_Click(
        object sender,
        RoutedEventArgs e)
    {
        await RunDefenderScanAsync("FullScan", "full");
    }

    private async Task RunDefenderScanAsync(
        string scanType,
        string scanName)
    {
        if (defenderScanInProgress)
            return;

        defenderScanInProgress = true;
        RunDefenderQuickScanButton.IsEnabled = false;
        RunDefenderFullScanButton.IsEnabled = false;
        DefenderScanProgressBar.Visibility = Visibility.Visible;
        DefenderScanStatusText.Foreground = Brushes.White;
        DefenderScanStatusText.Text =
            $"Requesting Microsoft Defender {scanName} scan...";

        try
        {
            string windowsDirectory =
                Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string systemDirectory =
                Environment.Is64BitOperatingSystem &&
                !Environment.Is64BitProcess
                    ? Path.Combine(windowsDirectory, "Sysnative")
                    : Environment.SystemDirectory;
            string powershellPath = Path.Combine(
                systemDirectory,
                @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(powershellPath))
                throw new FileNotFoundException(
                    "Windows PowerShell was not found.",
                    powershellPath);

            ProcessStartInfo startInfo = new(powershellPath)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add(
                "$ErrorActionPreference = 'Stop'; try { " +
                "Import-Module Defender -ErrorAction Stop; " +
                $"Start-MpScan -ScanType {scanType} -ErrorAction Stop; exit 0 " +
                "} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }");

            using Process process = new()
            {
                StartInfo = startInfo
            };
            if (!process.Start())
                throw new InvalidOperationException(
                    "Could not start the Microsoft Defender scan command.");

            Task<string> standardOutput =
                process.StandardOutput.ReadToEndAsync();
            Task<string> standardError =
                process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string output = await standardOutput;
            string error = await standardError;

            if (process.ExitCode == 0)
            {
                DefenderScanStatusText.Text =
                    $"Microsoft Defender {scanName} scan started. " +
                    "Check Windows Security > Protection history for results.";
                DefenderScanStatusText.Foreground =
                    new SolidColorBrush(Color.FromRgb(85, 255, 155));
            }
            else
            {
                string details = string.IsNullOrWhiteSpace(error)
                    ? output.Trim()
                    : error.Trim();
                DefenderScanStatusText.Text =
                    $"Microsoft Defender {scanName} scan failed (exit code {process.ExitCode}). " +
                    details;
                DefenderScanStatusText.Foreground = Brushes.OrangeRed;
            }
        }
        catch (Win32Exception exception)
        {
            DefenderScanStatusText.Text =
                $"Could not start Microsoft Defender: {exception.Message}";
            DefenderScanStatusText.Foreground = Brushes.OrangeRed;
        }
        catch (IOException exception)
        {
            DefenderScanStatusText.Text =
                $"Microsoft Defender scan failed: {exception.Message}";
            DefenderScanStatusText.Foreground = Brushes.OrangeRed;
        }
        catch (InvalidOperationException exception)
        {
            DefenderScanStatusText.Text =
                $"Microsoft Defender scan failed: {exception.Message}";
            DefenderScanStatusText.Foreground = Brushes.OrangeRed;
        }
        finally
        {
            defenderScanInProgress = false;
            RunDefenderQuickScanButton.IsEnabled = true;
            RunDefenderFullScanButton.IsEnabled = true;
            DefenderScanProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private static string ReadWindowsSecurityStatus()
    {
        List<string> statusLines = new();
        AppendDefenderStatus(statusLines);
        AppendFirewallStatus(statusLines);
        return string.Join(Environment.NewLine, statusLines);
    }

    private static void AppendDefenderStatus(ICollection<string> statusLines)
    {
        try
        {
            using ManagementObjectSearcher searcher = new(
                @"\\.\root\Microsoft\Windows\Defender",
                "SELECT AntivirusEnabled, RealTimeProtectionEnabled FROM MSFT_MpComputerStatus");
            using ManagementObjectCollection results = searcher.Get();
            ManagementObject? status = results
                .Cast<ManagementObject>()
                .FirstOrDefault();

            if (status == null)
            {
                statusLines.Add("Microsoft Defender status: unavailable.");
                return;
            }

            using (status)
            {
                statusLines.Add(
                    $"Microsoft Defender Antivirus: {FormatSecurityToggle(status["AntivirusEnabled"])}");
                statusLines.Add(
                    $"Real-time protection: {FormatSecurityToggle(status["RealTimeProtectionEnabled"])}");
            }
        }
        catch (ManagementException exception)
        {
            statusLines.Add(
                $"Microsoft Defender status unavailable: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            statusLines.Add(
                $"Microsoft Defender status unavailable: {exception.Message}");
        }
        catch (COMException exception)
        {
            statusLines.Add(
                $"Microsoft Defender status unavailable: {exception.Message}");
        }
    }

    private static void AppendFirewallStatus(ICollection<string> statusLines)
    {
        try
        {
            using ManagementObjectSearcher searcher = new(
                @"\\.\root\StandardCimv2",
                "SELECT Name, Enabled FROM MSFT_NetFirewallProfile");
            using ManagementObjectCollection profiles = searcher.Get();
            int profileCount = 0;

            foreach (ManagementObject profile in profiles)
            {
                using (profile)
                {
                    string profileName =
                        profile["Name"]?.ToString() ?? "Unknown profile";
                    string enabled =
                        FormatSecurityToggle(profile["Enabled"]);
                    statusLines.Add(
                        $"Windows Firewall ({profileName}): {enabled}");
                    profileCount++;
                }
            }

            if (profileCount == 0)
                statusLines.Add("Windows Firewall status: unavailable.");
        }
        catch (ManagementException exception)
        {
            statusLines.Add(
                $"Windows Firewall status unavailable: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            statusLines.Add(
                $"Windows Firewall status unavailable: {exception.Message}");
        }
        catch (COMException exception)
        {
            statusLines.Add(
                $"Windows Firewall status unavailable: {exception.Message}");
        }
    }

    private async Task RefreshSignalTraceAsync()
    {
        if (signalTraceRefreshInProgress)
            return;

        signalTraceRefreshInProgress = true;
        try
        {
            SignalTraceSnapshot snapshot = await Task.Run(ReadSignalTrace);
            SignalTraceNetworkText.Text =
                $"{snapshot.NetworkName} | Signal " +
                (snapshot.SignalPercent is int signal
                    ? $"{signal}%"
                    : "unavailable");
            SignalTraceStrengthBar.Value = snapshot.SignalPercent ?? 0;
            SignalTraceDetailsText.Text =
                $"Gateway: {snapshot.GatewayAddress ?? "unavailable"} | " +
                $"Ping: {(snapshot.AverageLatencyMilliseconds is double latency ? $"{latency:F0} ms" : "no reply")} | " +
                $"Loss: {(snapshot.PacketLossPercent is int loss ? $"{loss}%" : "unavailable")}" +
                (snapshot.ErrorMessage is null
                    ? string.Empty
                    : $"{Environment.NewLine}{snapshot.ErrorMessage}");
        }
        catch (Exception exception) when (
            exception is Win32Exception or
                IOException or
                InvalidOperationException or
                NetworkInformationException or
                PingException)
        {
            SignalTraceNetworkText.Text = "Signal trace unavailable.";
            SignalTraceStrengthBar.Value = 0;
            SignalTraceDetailsText.Text = exception.Message;
        }
        finally
        {
            signalTraceRefreshInProgress = false;
        }
    }

    private SignalTraceSnapshot ReadSignalTrace()
    {
        ProcessStartInfo startInfo = new(
            Path.Combine(Environment.SystemDirectory, "netsh.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("wlan");
        startInfo.ArgumentList.Add("show");
        startInfo.ArgumentList.Add("interfaces");

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "Could not start netsh to read Wi-Fi status.");
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        string output = outputTask.GetAwaiter().GetResult();
        string error = errorTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(error)
                    ? $"netsh exited with code {process.ExitCode}."
                    : error.Trim());
        }

        Match networkMatch = Regex.Match(
            output,
            @"^\s*SSID\s*:\s*(?<name>.+?)\s*$",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);
        Match signalMatch = Regex.Match(
            output,
            @"^\s*Signal\s*:\s*(?<signal>\d+)\s*%",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);
        string networkName = networkMatch.Success
            ? networkMatch.Groups["name"].Value
            : "Wi-Fi disconnected";
        int? signalPercent = signalMatch.Success &&
            int.TryParse(signalMatch.Groups["signal"].Value, out int signal)
                ? Math.Clamp(signal, 0, 100)
                : null;

        string? gatewayAddress = GetWifiGatewayAddress();
        if (gatewayAddress is null)
        {
            return new SignalTraceSnapshot(
                networkName,
                signalPercent,
                null,
                null,
                null,
                signalPercent is null
                    ? "Windows did not report a connected Wi-Fi signal."
                    : null);
        }

        int sent = 0;
        int received = 0;
        long latencyTotal = 0;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            using Ping ping = new();
            sent++;
            try
            {
                PingReply reply = ping.Send(gatewayAddress, 500);
                if (reply.Status == IPStatus.Success)
                {
                    received++;
                    latencyTotal += reply.RoundtripTime;
                }
            }
            catch (PingException)
            {
            }
        }

        return new SignalTraceSnapshot(
            networkName,
            signalPercent,
            gatewayAddress,
            received > 0 ? (double)latencyTotal / received : null,
            sent > 0 ? (int)Math.Round((sent - received) * 100d / sent) : null,
            signalPercent is null
                ? "Wi-Fi signal percentage was not reported by Windows."
                : null);
    }

    private async Task RefreshNetwatchAsync()
    {
        if (netwatchRefreshInProgress)
            return;

        netwatchRefreshInProgress = true;
        try
        {
            NetwatchSnapshot snapshot =
                await Task.Run(ReadNetwatchConnections);
            NetwatchSummaryText.Text =
                $"{snapshot.TotalConnections} active IPv4 TCP connections | showing up to 8";
            NetwatchConnectionsText.Text = snapshot.Connections.Count > 0
                ? string.Join(
                    Environment.NewLine,
                    snapshot.Connections.Select(connection =>
                        $"{connection.ProcessName} [{connection.ProcessId}]  " +
                        $"{connection.LocalEndpoint} -> {connection.RemoteEndpoint}  " +
                        connection.State))
                : "No active IPv4 TCP connections.";
        }
        catch (Win32Exception exception)
        {
            NetwatchSummaryText.Text = "Connection table unavailable.";
            NetwatchConnectionsText.Text = exception.Message;
        }
        catch (InvalidOperationException exception)
        {
            NetwatchSummaryText.Text = "Connection table unavailable.";
            NetwatchConnectionsText.Text = exception.Message;
        }
        finally
        {
            netwatchRefreshInProgress = false;
        }
    }

    private static NetwatchSnapshot ReadNetwatchConnections()
    {
        const int addressFamilyIpv4 = 2;
        const int tcpTableOwnerPidAll = 5;
        const uint errorInsufficientBuffer = 122;
        const uint errorNoData = 232;
        int bufferSize = 0;
        uint result = GetExtendedTcpTable(
            IntPtr.Zero,
            ref bufferSize,
            true,
            addressFamilyIpv4,
            tcpTableOwnerPidAll,
            0);
        if (result == errorNoData)
            return new NetwatchSnapshot(0, Array.Empty<NetwatchConnection>());
        if (result != errorInsufficientBuffer && result != 0)
            throw new Win32Exception((int)result);
        if (bufferSize <= 0)
            return new NetwatchSnapshot(0, Array.Empty<NetwatchConnection>());

        IntPtr table = Marshal.AllocHGlobal(bufferSize);
        try
        {
            result = GetExtendedTcpTable(
                table,
                ref bufferSize,
                true,
                addressFamilyIpv4,
                tcpTableOwnerPidAll,
                0);
            if (result == errorNoData)
                return new NetwatchSnapshot(0, Array.Empty<NetwatchConnection>());
            if (result != 0)
                throw new Win32Exception((int)result);

            int rowCount = Marshal.ReadInt32(table);
            int rowSize = Marshal.SizeOf<TcpRowOwnerPid>();
            if (rowCount < 0 || rowCount > (bufferSize - sizeof(int)) / rowSize)
                throw new InvalidOperationException(
                    "Windows returned an invalid TCP connection table.");

            List<NetwatchConnection> activeConnections = new();
            IntPtr rowPointer = IntPtr.Add(table, sizeof(int));
            for (int rowIndex = 0; rowIndex < rowCount; rowIndex++)
            {
                TcpRowOwnerPid row =
                    Marshal.PtrToStructure<TcpRowOwnerPid>(rowPointer);
                rowPointer = IntPtr.Add(rowPointer, rowSize);
                string state = row.State switch
                {
                    3 => "SYN-SENT",
                    4 => "SYN-RECEIVED",
                    5 => "ESTABLISHED",
                    _ => string.Empty
                };
                if (state.Length == 0)
                    continue;

                string processName;
                try
                {
                    using Process process =
                        Process.GetProcessById((int)row.OwningProcessId);
                    processName = process.ProcessName;
                }
                catch (ArgumentException)
                {
                    processName = "process ended";
                }
                catch (InvalidOperationException)
                {
                    processName = "process ended";
                }
                catch (Win32Exception)
                {
                    processName = "restricted process";
                }

                activeConnections.Add(new NetwatchConnection(
                    processName,
                    row.OwningProcessId,
                    FormatTcpEndpoint(row.LocalAddress, row.LocalPort),
                    FormatTcpEndpoint(row.RemoteAddress, row.RemotePort),
                    state));
            }

            List<NetwatchConnection> displayedConnections = activeConnections
                .OrderBy(connection => connection.ProcessName)
                .ThenBy(connection => connection.RemoteEndpoint)
                .Take(8)
                .ToList();
            return new NetwatchSnapshot(
                activeConnections.Count,
                displayedConnections);
        }
        finally
        {
            Marshal.FreeHGlobal(table);
        }
    }

    private void StartIncomingPingMonitor()
    {
        CancellationTokenSource cancellation = new();
        incomingPingMonitorCancellation = cancellation;
        CancellationToken cancellationToken = cancellation.Token;
        _ = Task.Run(() => MonitorIncomingPings(cancellationToken));
    }

    private void MonitorIncomingPings(CancellationToken cancellationToken)
    {
        try
        {
            using Socket listener = new(
                AddressFamily.InterNetwork,
                SocketType.Raw,
                ProtocolType.Icmp);
            listener.ReceiveTimeout = 1000;
            listener.Bind(new IPEndPoint(IPAddress.Any, 0));

            HashSet<IPAddress> localAddresses = GetLocalIpv4Addresses();
            HashSet<string> reportedSources =
                new(StringComparer.OrdinalIgnoreCase);
            DateTime nextAddressRefresh = DateTime.UtcNow.AddSeconds(30);
            byte[] packet = new byte[65535];
            PostPingMonitorStatus(
                "Inbound IPv4 ping monitoring active. No sources seen this session.",
                false);

            while (!cancellationToken.IsCancellationRequested)
            {
                if (DateTime.UtcNow >= nextAddressRefresh)
                {
                    localAddresses = GetLocalIpv4Addresses();
                    nextAddressRefresh = DateTime.UtcNow.AddSeconds(30);
                }

                EndPoint remoteEndpoint = new IPEndPoint(IPAddress.Any, 0);
                try
                {
                    int packetLength =
                        listener.ReceiveFrom(packet, ref remoteEndpoint);
                    if (TryReadIncomingEchoSource(
                            packet,
                            packetLength,
                            localAddresses,
                            out IPAddress? source) &&
                        source is not null &&
                        reportedSources.Add(source.ToString()))
                    {
                        pendingIncomingPingSources.Enqueue(source);
                    }
                }
                catch (SocketException exception) when (
                    exception.SocketErrorCode == SocketError.TimedOut)
                {
                }
                catch (SocketException exception) when (
                    cancellationToken.IsCancellationRequested ||
                    exception.SocketErrorCode == SocketError.OperationAborted)
                {
                    break;
                }
            }
        }
        catch (SocketException exception)
        {
            PostPingMonitorStatus(
                $"Inbound ping monitor unavailable: {exception.Message}",
                true);
        }
        catch (UnauthorizedAccessException exception)
        {
            PostPingMonitorStatus(
                $"Inbound ping monitor needs administrator permission: {exception.Message}",
                true);
        }
        catch (PlatformNotSupportedException exception)
        {
            PostPingMonitorStatus(
                $"Inbound ping monitoring is not supported: {exception.Message}",
                true);
        }
        catch (NetworkInformationException exception)
        {
            PostPingMonitorStatus(
                $"Could not enumerate local network addresses: {exception.Message}",
                true);
        }
    }

    private static HashSet<IPAddress> GetLocalIpv4Addresses()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(networkInterface =>
                networkInterface.GetIPProperties().UnicastAddresses)
            .Select(address => address.Address)
            .Where(address =>
                address.AddressFamily == AddressFamily.InterNetwork)
            .ToHashSet();
    }

    private static bool TryReadIncomingEchoSource(
        byte[] packet,
        int packetLength,
        ISet<IPAddress> localAddresses,
        out IPAddress? sourceAddress)
    {
        sourceAddress = null;
        if (packetLength < 28 ||
            packetLength > packet.Length ||
            (packet[0] >> 4) != 4)
            return false;

        int ipHeaderLength = (packet[0] & 0x0F) * 4;
        if (ipHeaderLength < 20 ||
            packetLength < ipHeaderLength + 8 ||
            packet[9] != (byte)ProtocolType.Icmp)
            return false;

        IPAddress destinationAddress = new(new[]
        {
            packet[16], packet[17], packet[18], packet[19]
        });
        if (!localAddresses.Contains(destinationAddress))
            return false;

        int icmpOffset = ipHeaderLength;
        if (packet[icmpOffset] != 8 || packet[icmpOffset + 1] != 0)
            return false;

        sourceAddress = new IPAddress(new[]
        {
            packet[12], packet[13], packet[14], packet[15]
        });
        return true;
    }

    private void PostPingMonitorStatus(string message, bool isError)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (incomingPingAlerts.Count > 0)
                return;

            NetwatchPingAlertText.Text = message;
            NetwatchPingAlertText.Foreground =
                isError ? Brushes.OrangeRed : Brushes.LightGray;
        }));
    }

    private void DrainIncomingPingAlerts()
    {
        bool newSourceFound = false;
        while (pendingIncomingPingSources.TryDequeue(out IPAddress? source))
        {
            string address = source.ToString();
            if (!observedIncomingPingSources.Add(address))
                continue;

            string classification = IsPrivateIpv4Address(source)
                ? "PRIVATE / LOCAL"
                : "NON-PRIVATE";
            incomingPingAlerts.Add(new IncomingPingAlert(
                address,
                classification,
                DateTime.Now));
            newSourceFound = true;
        }

        if (!newSourceFound)
            return;

        NetwatchPingAlertText.Text =
            $"PING ALERTS ({incomingPingAlerts.Count} unique source(s), once per session)" +
            Environment.NewLine +
            string.Join(
                Environment.NewLine,
                incomingPingAlerts
                    .OrderByDescending(alert => alert.FirstSeen)
                    .Take(4)
                    .Select(alert =>
                        $"{alert.FirstSeen:HH:mm:ss}  {alert.Address}  [{alert.Classification}]"));
        NetwatchPingAlertText.Foreground = incomingPingAlerts.Any(alert =>
            alert.Classification == "NON-PRIVATE")
                ? Brushes.OrangeRed
                : Brushes.Orange;
        UpdateWarnings(latestCpuTemperature, latestGpuTemperature);
    }

    private static bool IsPrivateIpv4Address(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
            return true;

        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
            (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
            (bytes[0] == 192 && bytes[1] == 168) ||
            (bytes[0] == 169 && bytes[1] == 254) ||
            (bytes[0] == 100 && bytes[1] is >= 64 and <= 127);
    }

    private static string FormatTcpEndpoint(uint address, uint port)
    {
        string ipAddress = new IPAddress(BitConverter.GetBytes(address)).ToString();
        ushort hostPort = unchecked((ushort)IPAddress.NetworkToHostOrder(
            unchecked((short)(port & 0xFFFF))));
        return $"{ipAddress}:{hostPort}";
    }

    private async Task RefreshSystemIntegrityAsync()
    {
        if (systemIntegrityRefreshInProgress)
            return;

        systemIntegrityRefreshInProgress = true;
        try
        {
            SystemIntegrityStatusText.Text =
                await Task.Run(ReadSystemIntegrityStatus);
        }
        finally
        {
            systemIntegrityRefreshInProgress = false;
        }
    }

    private static string ReadSystemIntegrityStatus()
    {
        List<string> statusLines = new();
        AppendSecureBootStatus(statusLines);
        AppendTpmStatus(statusLines);
        AppendUacStatus(statusLines);
        AppendBitLockerStatus(statusLines);
        return string.Join(Environment.NewLine, statusLines);
    }

    private static void AppendSecureBootStatus(ICollection<string> statusLines)
    {
        try
        {
            using RegistryKey? stateKey = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\SecureBoot\State",
                false);
            object? value = stateKey?.GetValue("UEFISecureBootEnabled");
            statusLines.Add(value is int enabled
                ? $"Secure Boot: {(enabled == 1 ? "On" : "Off")}"
                : "Secure Boot: not reported (legacy BIOS or unavailable)");
        }
        catch (UnauthorizedAccessException exception)
        {
            statusLines.Add($"Secure Boot status unavailable: {exception.Message}");
        }
        catch (IOException exception)
        {
            statusLines.Add($"Secure Boot status unavailable: {exception.Message}");
        }
        catch (System.Security.SecurityException exception)
        {
            statusLines.Add($"Secure Boot status unavailable: {exception.Message}");
        }
    }

    private static void AppendTpmStatus(ICollection<string> statusLines)
    {
        try
        {
            using ManagementObjectSearcher searcher = new(
                @"\\.\root\CIMV2\Security\MicrosoftTpm",
                "SELECT IsEnabled_InitialValue, IsActivated_InitialValue, SpecVersion FROM Win32_Tpm");
            using ManagementObjectCollection results = searcher.Get();
            ManagementObject? tpm = results
                .Cast<ManagementObject>()
                .FirstOrDefault();
            if (tpm is null)
            {
                statusLines.Add("TPM: not detected.");
                return;
            }

            using (tpm)
            {
                string version = tpm["SpecVersion"]?.ToString() ?? "version unknown";
                statusLines.Add(
                    $"TPM: enabled {FormatSecurityToggle(tpm["IsEnabled_InitialValue"])}, " +
                    $"activated {FormatSecurityToggle(tpm["IsActivated_InitialValue"])} ({version})");
            }
        }
        catch (ManagementException exception)
        {
            statusLines.Add($"TPM status unavailable: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            statusLines.Add($"TPM status unavailable: {exception.Message}");
        }
        catch (COMException exception)
        {
            statusLines.Add($"TPM status unavailable: {exception.Message}");
        }
        catch (System.Security.SecurityException exception)
        {
            statusLines.Add($"TPM status unavailable: {exception.Message}");
        }
    }

    private static void AppendUacStatus(ICollection<string> statusLines)
    {
        try
        {
            using RegistryKey? policyKey = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System",
                false);
            object? value = policyKey?.GetValue("EnableLUA");
            statusLines.Add(value is int enabled
                ? $"User Account Control: {(enabled == 1 ? "On" : "Off")}"
                : "User Account Control: status unavailable");
        }
        catch (UnauthorizedAccessException exception)
        {
            statusLines.Add($"UAC status unavailable: {exception.Message}");
        }
        catch (IOException exception)
        {
            statusLines.Add($"UAC status unavailable: {exception.Message}");
        }
        catch (System.Security.SecurityException exception)
        {
            statusLines.Add($"UAC status unavailable: {exception.Message}");
        }
    }

    private static void AppendBitLockerStatus(ICollection<string> statusLines)
    {
        try
        {
            using ManagementObjectSearcher searcher = new(
                @"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption",
                "SELECT DriveLetter FROM Win32_EncryptableVolume");
            using ManagementObjectCollection volumes = searcher.Get();
            List<string> volumeStatuses = new();
            foreach (ManagementObject volume in volumes)
            {
                using (volume)
                using (ManagementBaseObject? result =
                       volume.InvokeMethod("GetProtectionStatus", null, null))
                {
                    string driveLetter =
                        volume["DriveLetter"]?.ToString() ?? "Volume";
                    string state = result?["ProtectionStatus"]?.ToString() switch
                    {
                        "0" => "Off",
                        "1" => "On",
                        "2" => "Unknown",
                        _ => "Unavailable"
                    };
                    volumeStatuses.Add($"{driveLetter} {state}");
                }
            }

            statusLines.Add(volumeStatuses.Count > 0
                ? $"BitLocker: {string.Join(", ", volumeStatuses)}"
                : "BitLocker: no encryptable volumes reported");
        }
        catch (ManagementException exception)
        {
            statusLines.Add($"BitLocker status unavailable: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            statusLines.Add($"BitLocker status unavailable: {exception.Message}");
        }
        catch (COMException exception)
        {
            statusLines.Add($"BitLocker status unavailable: {exception.Message}");
        }
        catch (System.Security.SecurityException exception)
        {
            statusLines.Add($"BitLocker status unavailable: {exception.Message}");
        }
    }

    private static string FormatSecurityToggle(object? value)
    {
        bool? enabled = value switch
        {
            bool booleanValue => booleanValue,
            byte numericValue => numericValue != 0,
            ushort numericValue => numericValue != 0,
            uint numericValue => numericValue != 0,
            int numericValue => numericValue != 0,
            _ => null
        };

        return enabled.HasValue
            ? enabled.Value ? "On" : "Off"
            : "Unknown";
    }

    private void UpdateNetworkStats()
    {
        NetworkInterface[] networkInterfaces;
        try
        {
            networkInterfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException exception)
        {
            SetNetworkUnavailable(
                $"Network stats unavailable (error {exception.ErrorCode})");
            return;
        }

        UpdateNetworkAdapterStats(
            networkInterfaces,
            networkInterface =>
                networkInterface.NetworkInterfaceType ==
                NetworkInterfaceType.Wireless80211,
            WifiAdapterText,
            WifiStatsText,
            "Wi-Fi");
        UpdateNetworkAdapterStats(
            networkInterfaces,
            networkInterface => networkInterface.NetworkInterfaceType
                .ToString()
                .Contains("Ethernet", StringComparison.OrdinalIgnoreCase),
            EthernetAdapterText,
            EthernetStatsText,
            "Ethernet");
    }

    private async Task RefreshWifiDevicesAsync(bool forceLogin)
    {
        if (routerRefreshInProgress)
            return;

        routerRefreshInProgress = true;
        try
        {
            if (forceLogin)
                ResetRouterSession();

            string host = RouterAddressTextBox.Text.Trim();
            string username = RouterUsernameTextBox.Text.Trim();
            string password = RouterPasswordBox.Password;

            if (string.IsNullOrWhiteSpace(password))
            {
                UpdateLocalNetworkDevices();
                return;
            }

            if (!IPAddress.TryParse(host, out IPAddress? hostAddress) ||
                hostAddress.AddressFamily != AddressFamily.InterNetwork)
            {
                SetWifiDevicesUnavailable(
                    "Enter the router's IPv4 address in Settings.");
                return;
            }

            if (string.IsNullOrWhiteSpace(username))
            {
                SetWifiDevicesUnavailable(
                    "Enter the router admin username in Settings.");
                return;
            }

            if (forceLogin ||
                !routerLoggedIn ||
                !string.Equals(routerSessionHost, host, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(routerSessionUsername, username, StringComparison.Ordinal))
            {
                if (!forceLogin)
                    ResetRouterSession();
                routerHttpClient = new HttpClient(new HttpClientHandler
                {
                    CookieContainer = new CookieContainer(),
                        UseCookies = true,
                        ServerCertificateCustomValidationCallback =
                            (request, certificate, _, errors) =>
                                IsRouterCertificateAcceptable(
                                    host,
                                    request,
                                    certificate,
                                    errors)
                })
                {
                    Timeout = TimeSpan.FromSeconds(8)
                };

                (Uri endpoint, int loginMethod) =
                    await DiscoverRouterAsync(host);
                routerSoapEndpoint = endpoint;
                await LoginToRouterAsync(
                    endpoint,
                    username,
                    password,
                    loginMethod);

                routerSessionHost = host;
                routerSessionUsername = username;
                routerLoggedIn = true;
            }

            List<(string Address, string Name)> devices =
                await GetRouterAttachedDevicesAsync();

            TrackNetworkDevices(devices.Select(device =>
                (device.Address, FormatDeviceDetails(
                    device.Address,
                    device.Name))));
            WifiDevicesStatusText.Text =
                $"Router-reported clients (wired + Wi-Fi): {devices.Count}";
            WifiDevicesPanel.Children.Clear();
            if (devices.Count == 0)
            {
                WifiDevicesPanel.Children.Add(new TextBlock
                {
                    Text = "The router returned no client IP addresses.",
                    Foreground = Brushes.White,
                    FontSize = 12
                });
                return;
            }

            foreach ((string address, string name) in devices)
            {
                WifiDevicesPanel.Children.Add(new TextBlock
                {
                    Text = newNetworkDeviceDetails.ContainsKey(address)
                        ? $"[NEW] {FormatDeviceDetails(address, name)}"
                        : string.IsNullOrWhiteSpace(name)
                        ? address
                        : $"{address}  |  {name}",
                    Foreground = Brushes.White,
                    FontSize = 12,
                    Margin = new Thickness(0, 1, 0, 1)
                });
            }
        }
        catch (HttpRequestException exception)
        {
            ResetRouterSession();
            SetWifiDevicesUnavailable(
                $"Router request failed: {exception.Message}");
        }
        catch (TaskCanceledException)
        {
            ResetRouterSession();
            SetWifiDevicesUnavailable("Router request timed out.");
        }
        catch (InvalidOperationException exception)
        {
            ResetRouterSession();
            SetWifiDevicesUnavailable(exception.Message);
        }
        catch (System.Xml.XmlException exception)
        {
            ResetRouterSession();
            SetWifiDevicesUnavailable(
                $"Router returned invalid XML: {exception.Message}");
        }
        finally
        {
            routerRefreshInProgress = false;
        }
    }

    private void UpdateLocalNetworkDevices()
    {
        NetworkInterface[] adapters;
        try
        {
            adapters = NetworkInterface.GetAllNetworkInterfaces()
                .Where(networkInterface =>
                    networkInterface.OperationalStatus == OperationalStatus.Up &&
                    (networkInterface.NetworkInterfaceType ==
                         NetworkInterfaceType.Wireless80211 ||
                     networkInterface.NetworkInterfaceType ==
                         NetworkInterfaceType.Ethernet))
                .ToArray();
        }
        catch (NetworkInformationException exception)
        {
            SetWifiDevicesUnavailable(
                $"Network device list unavailable (error {exception.ErrorCode})");
            return;
        }

        if (adapters.Length == 0)
        {
            SetWifiDevicesUnavailable(
                "No active Wi-Fi or Ethernet adapters were found.");
            return;
        }

        HashSet<string> localAddresses =
            new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> devices =
            new(StringComparer.OrdinalIgnoreCase);
        List<(NetworkInterface Adapter, IPAddress[] Addresses)> adapterAddressGroups =
            new();
        List<string> scanIssues = new();
        int successfulScans = 0;

        foreach (NetworkInterface adapter in adapters)
        {
            IPAddress[] adapterAddresses;
            try
            {
                adapterAddresses = adapter.GetIPProperties().UnicastAddresses
                    .Select(address => address.Address)
                    .Where(address =>
                        address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(address) &&
                        !address.ToString().StartsWith(
                            "169.254.",
                            StringComparison.Ordinal))
                    .ToArray();
            }
            catch (NetworkInformationException exception)
            {
                scanIssues.Add(
                    $"{adapter.Name}: address lookup failed (error {exception.ErrorCode})");
                continue;
            }

            foreach (IPAddress adapterAddress in adapterAddresses)
                localAddresses.Add(adapterAddress.ToString());
            if (adapterAddresses.Length > 0)
                adapterAddressGroups.Add((adapter, adapterAddresses));
        }

        foreach ((NetworkInterface adapter, IPAddress[] adapterAddresses) in
                 adapterAddressGroups)
        {
            foreach (IPAddress adapterAddress in adapterAddresses)
            {
                string arpOutput;
                try
                {
                    arpOutput = ReadArpCache(adapterAddress);
                    successfulScans++;
                }
                catch (Win32Exception exception)
                {
                    scanIssues.Add(
                        $"{adapter.Name}: ARP lookup failed (error {exception.NativeErrorCode})");
                    continue;
                }
                catch (IOException exception)
                {
                    scanIssues.Add(
                        $"{adapter.Name}: ARP lookup failed ({exception.Message})");
                    continue;
                }
                catch (InvalidOperationException exception)
                {
                    scanIssues.Add($"{adapter.Name}: {exception.Message}");
                    continue;
                }

                foreach (Match match in ArpEntryPattern.Matches(arpOutput))
                {
                    string addressText = match.Groups["ip"].Value;
                    if (!IPAddress.TryParse(addressText, out IPAddress? address) ||
                        localAddresses.Contains(addressText))
                        continue;

                    byte firstOctet = address.GetAddressBytes()[0];
                    if (firstOctet >= 224)
                        continue;

                    string macAddress = match.Groups["mac"].Value.ToUpperInvariant();
                    if (macAddress == "00-00-00-00-00-00" ||
                        macAddress == "FF-FF-FF-FF-FF-FF")
                        continue;

                    devices.TryAdd(addressText, macAddress);
                }
            }
        }

        if (successfulScans == 0)
        {
            SetWifiDevicesUnavailable(scanIssues.Count > 0
                ? string.Join(Environment.NewLine, scanIssues)
                : "No IPv4 addresses were found on active Wi-Fi or Ethernet adapters.");
            return;
        }

        List<(string Address, string MacAddress)> deviceList = devices
            .OrderBy(device => device.Key, StringComparer.OrdinalIgnoreCase)
            .Select(device => (Address: device.Key, MacAddress: device.Value))
            .ToList();
        TrackNetworkDevices(deviceList.Select(device =>
            (device.Address, $"{device.Address} | {device.MacAddress}")));

        WifiDevicesStatusText.Text =
            $"Local Wi-Fi/Ethernet cache; recently seen devices: {deviceList.Count}";
        if (scanIssues.Count > 0)
        {
            WifiDevicesStatusText.Text +=
                $"{Environment.NewLine}Some adapters could not be scanned: {string.Join("; ", scanIssues)}";
        }

        WifiDevicesPanel.Children.Clear();
        if (deviceList.Count == 0)
        {
            WifiDevicesPanel.Children.Add(new TextBlock
            {
                Text = "No devices found in the local cache.",
                Foreground = Brushes.White,
                FontSize = 12
            });
            return;
        }

        foreach ((string address, string macAddress) in deviceList)
        {
            WifiDevicesPanel.Children.Add(new TextBlock
            {
                Text = newNetworkDeviceDetails.ContainsKey(address)
                    ? $"[NEW] {address}  |  {macAddress}"
                    : $"{address}  |  {macAddress}",
                Foreground = Brushes.White,
                FontSize = 12,
                Margin = new Thickness(0, 1, 0, 1)
            });
        }
    }

    private static string ReadArpCache(IPAddress wifiAddress)
    {
        ProcessStartInfo startInfo = new(
            Path.Combine(Environment.SystemDirectory, "arp.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-a");
        startInfo.ArgumentList.Add("-N");
        startInfo.ArgumentList.Add(wifiAddress.ToString());

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start arp.exe.");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"arp.exe exited with code {process.ExitCode}.");

        return output;
    }

    private string? GetWifiGatewayAddress()
    {
        try
        {
            NetworkInterface? wifiInterface = NetworkInterface.GetAllNetworkInterfaces()
                .Where(networkInterface =>
                    networkInterface.NetworkInterfaceType ==
                    NetworkInterfaceType.Wireless80211 &&
                    networkInterface.OperationalStatus == OperationalStatus.Up)
                .OrderByDescending(networkInterface =>
                    networkInterface.GetIPProperties().GatewayAddresses.Count > 0)
                .FirstOrDefault();

            return wifiInterface?.GetIPProperties().GatewayAddresses
                .Select(gateway => gateway.Address)
                .FirstOrDefault(address =>
                    address.AddressFamily == AddressFamily.InterNetwork)
                ?.ToString();
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    private async Task<(Uri Endpoint, int LoginMethod)> DiscoverRouterAsync(
        string host)
    {
        using HttpClient discoveryClient = new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback =
                (request, certificate, _, errors) =>
                    IsRouterCertificateAcceptable(
                        host,
                        request,
                        certificate,
                        errors)
        })
        {
            Timeout = TimeSpan.FromSeconds(3)
        };
        Uri[] settingsEndpoints =
        {
            new($"http://{host}/currentsetting.htm"),
            new($"https://{host}:443/currentsetting.htm"),
            new($"https://{host}:5043/currentsetting.htm"),
            new($"https://{host}:5555/currentsetting.htm")
        };
        Uri? settingsEndpoint = null;
        string? body = null;
        Exception? lastDiscoveryError = null;
        foreach (Uri candidate in settingsEndpoints)
        {
            try
            {
                using HttpResponseMessage response =
                    await discoveryClient.GetAsync(candidate);
                if (!response.IsSuccessStatusCode)
                    continue;

                string candidateBody =
                    await response.Content.ReadAsStringAsync();
                if (!candidateBody.Contains(
                        "Model=",
                        StringComparison.OrdinalIgnoreCase))
                    continue;

                settingsEndpoint = candidate;
                body = candidateBody;
                break;
            }
            catch (HttpRequestException exception)
            {
                lastDiscoveryError = exception;
            }
            catch (TaskCanceledException exception)
            {
                lastDiscoveryError = exception;
            }
        }

        if (settingsEndpoint == null || body == null)
        {
            throw new InvalidOperationException(
                "Could not discover Netgear router settings over HTTP or HTTPS." +
                (lastDiscoveryError == null
                    ? string.Empty
                    : $" {lastDiscoveryError.Message}"),
                lastDiscoveryError);
        }

        if (!body.Contains("Model=", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "The address did not return Netgear router settings.");

        Dictionary<string, string> settings = body
            .Split(new[] { '\r', '\n', '\t', ' ' },
                StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1],
                StringComparer.OrdinalIgnoreCase);

        int port;
        bool useHttps;
        if (settings.TryGetValue("SOAP_HTTPs_Port", out string? httpsPortText) &&
            int.TryParse(httpsPortText, out int configuredHttpsPort) &&
            configuredHttpsPort is > 0 and <= 65535)
        {
            port = configuredHttpsPort;
            useHttps = true;
        }
        else if (settingsEndpoint.Scheme == Uri.UriSchemeHttps)
        {
            port = settingsEndpoint.Port;
            useHttps = true;
        }
        else if (settings.TryGetValue("SOAP_HTTP_Port", out string? portText) &&
             int.TryParse(portText, out int configuredPort) &&
             configuredPort is > 0 and <= 65535)
        {
            port = configuredPort;
            useHttps = false;
        }
        else
        {
            port = 80;
            useHttps = false;
        }

        int loginMethod = settings.TryGetValue("LoginMethod", out string? methodText) &&
            int.TryParse(methodText.Split('.', 2)[0], out int configuredMethod) &&
            configuredMethod == 1
                ? 1
                : 2;

        string scheme = useHttps ? Uri.UriSchemeHttps : Uri.UriSchemeHttp;
        return (new Uri($"{scheme}://{host}:{port}/soap/server_sa/"), loginMethod);
    }

    private static bool IsRouterCertificateAcceptable(
        string host,
        HttpRequestMessage request,
        X509Certificate2? certificate,
        SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
            return true;

        const SslPolicyErrors allowedSelfSignedErrors =
            SslPolicyErrors.RemoteCertificateChainErrors |
            SslPolicyErrors.RemoteCertificateNameMismatch;
        return request.RequestUri != null &&
            string.Equals(
                request.RequestUri.Host,
                host,
                StringComparison.OrdinalIgnoreCase) &&
            certificate != null &&
            string.Equals(
                certificate.Subject,
                certificate.Issuer,
                StringComparison.OrdinalIgnoreCase) &&
            errors != SslPolicyErrors.RemoteCertificateNotAvailable &&
            (errors & ~allowedSelfSignedErrors) == 0;
    }

    private async Task<List<(string Address, string Name)>>
        GetRouterAttachedDevicesAsync()
    {
        XDocument response;
        try
        {
            response = await SendRouterSoapRequestAsync(
                "urn:NETGEAR-ROUTER:service:DeviceInfo:1#GetAttachDevice2",
                new XElement(
                    XName.Get(
                        "GetAttachDevice2",
                        "urn:NETGEAR-ROUTER:service:DeviceInfo:1")));
        }
        catch (HttpRequestException)
        {
            return await GetLegacyRouterAttachedDevicesAsync();
        }
        catch (InvalidOperationException)
        {
            return await GetLegacyRouterAttachedDevicesAsync();
        }

        XElement? attachDeviceList = response.Descendants()
            .FirstOrDefault(element =>
                element.Name.LocalName == "NewAttachDevice");
        XElement[] deviceElements = attachDeviceList?.Elements()
            .Where(element => element.Name.LocalName == "Device")
            .ToArray() ?? Array.Empty<XElement>();
        if (deviceElements.Length == 0)
            return await GetLegacyRouterAttachedDevicesAsync();

        return ParseRouterDeviceElements(deviceElements);
    }

    private async Task<List<(string Address, string Name)>>
        GetLegacyRouterAttachedDevicesAsync()
    {
        XDocument response = await SendRouterSoapRequestAsync(
            "urn:NETGEAR-ROUTER:service:DeviceInfo:1#GetAttachDevice",
            new XElement(
                XName.Get(
                    "GetAttachDevice",
                    "urn:NETGEAR-ROUTER:service:DeviceInfo:1")));
        string? attachedDevices = response.Descendants()
            .FirstOrDefault(element =>
                element.Name.LocalName == "NewAttachDevice")
            ?.Value;
        if (string.IsNullOrWhiteSpace(attachedDevices))
            return new List<(string Address, string Name)>();

        List<(string Address, string Name)> devices = new();
        foreach (string entry in attachedDevices.Split(
                     '@',
                     StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = entry.Split(';');
            if (fields.Length < 3)
                continue;

            string address = fields[1].Trim();
            string name = fields[2].Trim();
            if (IPAddress.TryParse(address, out IPAddress? parsedAddress) &&
                parsedAddress.AddressFamily == AddressFamily.InterNetwork)
            {
                devices.Add((address, name));
            }
        }

        return devices
            .DistinctBy(device => device.Address, StringComparer.OrdinalIgnoreCase)
            .OrderBy(device => device.Address, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<(string Address, string Name)>
        ParseRouterDeviceElements(IEnumerable<XElement> deviceElements)
    {
        return deviceElements
            .Select(element =>
            {
                string address = element.Elements()
                    .FirstOrDefault(child => child.Name.LocalName == "IP")
                    ?.Value.Trim() ?? string.Empty;
                string name = element.Elements()
                    .FirstOrDefault(child => child.Name.LocalName == "Name")
                    ?.Value.Trim() ?? string.Empty;
                return (Address: address, Name: name);
            })
            .Where(device =>
                IPAddress.TryParse(device.Address, out IPAddress? address) &&
                address.AddressFamily == AddressFamily.InterNetwork)
            .DistinctBy(device => device.Address, StringComparer.OrdinalIgnoreCase)
            .OrderBy(device => device.Address, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task LoginToRouterAsync(
        Uri endpoint,
        string username,
        string password,
        int loginMethod)
    {
        XNamespace deviceConfig =
            "urn:NETGEAR-ROUTER:service:DeviceConfig:1";
        string action;
        XElement body;
        if (loginMethod == 1)
        {
            XNamespace xsi =
                "http://www.w3.org/2001/XMLSchema-instance";
            body = new XElement(
                "Authenticate",
                new XAttribute(
                    XNamespace.Xmlns + "xsd",
                    "http://www.w3.org/2001/XMLSchema"),
                new XElement(
                    "NewUsername",
                    new XAttribute(xsi + "type", "xsd:string"),
                    username),
                new XElement(
                    "NewPassword",
                    new XAttribute(xsi + "type", "xsd:string"),
                    password));
            action =
                "urn:NETGEAR-ROUTER:service:ParentalControl:1#Authenticate";
        }
        else
        {
            body = new XElement(
                deviceConfig + "SOAPLogin",
                new XElement("Username", username),
                new XElement("Password", password));
            action =
                "urn:NETGEAR-ROUTER:service:DeviceConfig:1#SOAPLogin";
        }

        await SendRouterSoapRequestAsync(action, body, endpoint);
    }

    private async Task<XDocument> SendRouterSoapRequestAsync(
        string action,
        XElement body,
        Uri? endpoint = null)
    {
        if (routerHttpClient == null)
            throw new InvalidOperationException("Router session is not initialized.");

        XNamespace soap = "http://schemas.xmlsoap.org/soap/envelope/";
        string requestBody = new XDocument(
            new XElement(
                soap + "Envelope",
                new XAttribute(XNamespace.Xmlns + "v", soap),
                new XElement(
                    soap + "Header",
                    new XElement("SessionID", "A7D88AE69687E58D9A00")),
                new XElement(soap + "Body", body)))
            .ToString(SaveOptions.DisableFormatting);

        Uri targetEndpoint = endpoint ?? routerSoapEndpoint
            ?? throw new InvalidOperationException(
                "Router SOAP endpoint is unavailable.");
        using HttpRequestMessage request = new(
            HttpMethod.Post,
            targetEndpoint);
        request.Headers.TryAddWithoutValidation("SOAPAction", action);
        request.Content = new StringContent(
            requestBody,
            Encoding.UTF8,
            "text/xml");

        using HttpResponseMessage response =
            await routerHttpClient.SendAsync(request);
        string responseBody = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Router returned HTTP {(int)response.StatusCode}.");

        XDocument document = XDocument.Parse(responseBody);
        XElement? fault = document.Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "Fault");
        if (fault != null)
        {
            string faultMessage = fault.Descendants()
                .FirstOrDefault(element => element.Name.LocalName == "faultstring")
                ?.Value.Trim() ?? "SOAP fault";
            throw new InvalidOperationException(
                $"Router rejected the request: {faultMessage}");
        }

        string? responseCode = document.Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "ResponseCode")
            ?.Value.Trim();
        if (!string.IsNullOrEmpty(responseCode) &&
            responseCode != "0" &&
            responseCode != "000")
        {
            throw new InvalidOperationException(
                $"Router rejected the request (response code {responseCode}).");
        }

        return document;
    }

    private void ResetRouterSession()
    {
        routerHttpClient?.Dispose();
        routerHttpClient = null;
        routerSoapEndpoint = null;
        routerSessionHost = null;
        routerSessionUsername = null;
        routerLoggedIn = false;
    }

    private void SetWifiDevicesUnavailable(string message)
    {
        WifiDevicesStatusText.Text = message;
        WifiDevicesPanel.Children.Clear();
    }

    private void UpdateNetworkAdapterStats(
        IEnumerable<NetworkInterface> networkInterfaces,
        Func<NetworkInterface, bool> adapterFilter,
        TextBlock adapterText,
        TextBlock statsText,
        string adapterType)
    {
        if (adapterType == "Wi-Fi")
        {
            wifiDownloadBitsPerSecond = null;
            wifiUploadBitsPerSecond = null;
        }
        else if (adapterType == "Ethernet")
        {
            ethernetDownloadBitsPerSecond = null;
            ethernetUploadBitsPerSecond = null;
        }

        NetworkInterface? networkInterface = networkInterfaces
            .Where(adapterFilter)
            .OrderByDescending(networkInterface =>
                networkInterface.OperationalStatus == OperationalStatus.Up)
            .FirstOrDefault();

        if (networkInterface == null)
        {
            adapterText.Text = $"{adapterType}: adapter not found";
            statsText.Text = "Link -- | Down -- | Up --";
            if (adapterType == "Wi-Fi")
                ResetWifiSpeedGraph();
            else if (adapterType == "Ethernet")
                ResetEthernetSpeedGraph();
            return;
        }

        bool isConnected =
            networkInterface.OperationalStatus == OperationalStatus.Up;
        adapterText.Text =
            $"{adapterType}: {networkInterface.Name} ({(isConnected ? "Connected" : "Disconnected")})";
        string linkSpeed = networkInterface.Speed > 0
            ? FormatBitsPerSecond(networkInterface.Speed)
            : "unavailable";

        if (!isConnected)
        {
            statsText.Text = $"Link {linkSpeed} | Down disconnected | Up disconnected";
            networkSamples.Remove(networkInterface.Id);
            if (adapterType == "Wi-Fi")
                ResetWifiSpeedGraph();
            else if (adapterType == "Ethernet")
                ResetEthernetSpeedGraph();
            return;
        }

        try
        {
            IPInterfaceStatistics statistics = networkInterface.GetIPStatistics();
            DateTime sampleTime = DateTime.UtcNow;
            string downloadRate = "sampling...";
            string uploadRate = "sampling...";
            double? downloadRateBitsPerSecond = null;
            double? uploadRateBitsPerSecond = null;
            if (networkSamples.TryGetValue(
                    networkInterface.Id,
                    out NetworkSample? previousSample) &&
                previousSample != null &&
                sampleTime > previousSample.SampledAt &&
                statistics.BytesReceived >= previousSample.BytesReceived &&
                statistics.BytesSent >= previousSample.BytesSent)
            {
                double elapsedSeconds =
                    (sampleTime - previousSample.SampledAt).TotalSeconds;
                downloadRateBitsPerSecond =
                    (statistics.BytesReceived - previousSample.BytesReceived) *
                    8d / elapsedSeconds;
                uploadRateBitsPerSecond =
                    (statistics.BytesSent - previousSample.BytesSent) *
                    8d / elapsedSeconds;
                downloadRate = FormatBitsPerSecond(downloadRateBitsPerSecond.Value);
                uploadRate = FormatBitsPerSecond(uploadRateBitsPerSecond.Value);
            }

            if (adapterType == "Wi-Fi")
                AddWifiSpeedSample(
                    downloadRateBitsPerSecond ?? 0,
                    uploadRateBitsPerSecond ?? 0);
            else if (adapterType == "Ethernet")
                AddEthernetSpeedSample(
                    downloadRateBitsPerSecond ?? 0,
                    uploadRateBitsPerSecond ?? 0);

            statsText.Text =
                $"Link {linkSpeed} | Down {downloadRate} | Up {uploadRate}";
            if (adapterType == "Wi-Fi")
            {
                wifiDownloadBitsPerSecond = downloadRateBitsPerSecond;
                wifiUploadBitsPerSecond = uploadRateBitsPerSecond;
            }
            else if (adapterType == "Ethernet")
            {
                ethernetDownloadBitsPerSecond = downloadRateBitsPerSecond;
                ethernetUploadBitsPerSecond = uploadRateBitsPerSecond;
            }
            networkSamples[networkInterface.Id] = new NetworkSample(
                statistics.BytesReceived,
                statistics.BytesSent,
                sampleTime);
        }
        catch (NetworkInformationException exception)
        {
            statsText.Text = $"Link {linkSpeed} | Traffic unavailable ({exception.ErrorCode})";
            networkSamples.Remove(networkInterface.Id);
            if (adapterType == "Wi-Fi")
                ResetWifiSpeedGraph();
            else if (adapterType == "Ethernet")
                ResetEthernetSpeedGraph();
        }
    }

    private void SetNetworkUnavailable(string message)
    {
        WifiAdapterText.Text = message;
        WifiStatsText.Text = "Link -- | Down -- | Up --";
        EthernetAdapterText.Text = message;
        EthernetStatsText.Text = "Link -- | Down -- | Up --";
        wifiDownloadBitsPerSecond = null;
        wifiUploadBitsPerSecond = null;
        ethernetDownloadBitsPerSecond = null;
        ethernetUploadBitsPerSecond = null;
        networkSamples.Clear();
        ResetNetworkSpeedGraph();
    }

    private void PublishAssistantTelemetry()
    {
        string directory = Path.GetDirectoryName(AssistantTelemetryPath)
            ?? throw new InvalidOperationException(
                "The assistant telemetry directory is unavailable.");
        string temporaryPath =
            $"{AssistantTelemetryPath}.{Environment.ProcessId}.tmp";
        AssistantTelemetry telemetry = new(
            DateTime.UtcNow,
            latestCpuTemperature,
            latestGpuTemperature,
            wifiDownloadBitsPerSecond,
            wifiUploadBitsPerSecond,
            ethernetDownloadBitsPerSecond,
            ethernetUploadBitsPerSecond);

        try
        {
            Directory.CreateDirectory(directory);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(
                telemetry,
                AssistantTelemetryJsonOptions);
            File.WriteAllBytes(temporaryPath, json);
            File.Move(temporaryPath, AssistantTelemetryPath, true);
        }
        catch (IOException exception)
        {
            Trace.TraceError(
                $"Could not publish PC Monitoring telemetry: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            Trace.TraceError(
                $"Could not publish PC Monitoring telemetry: {exception.Message}");
        }
    }

    private static string FormatBitsPerSecond(double bitsPerSecond)
    {
        return bitsPerSecond >= 1_000_000
            ? $"{bitsPerSecond / 1_000_000:F1} Mbps"
            : $"{bitsPerSecond / 1_000:F0} Kbps";
    }

    private void AddWifiSpeedSample(
        double downloadBitsPerSecond,
        double uploadBitsPerSecond)
    {
        wifiDownloadSamples.Add(Math.Max(0, downloadBitsPerSecond));
        wifiUploadSamples.Add(Math.Max(0, uploadBitsPerSecond));

        if (wifiDownloadSamples.Count > NetworkSpeedGraphSampleCount)
        {
            wifiDownloadSamples.RemoveAt(0);
            wifiUploadSamples.RemoveAt(0);
        }

        DrawNetworkSpeedGraph();
    }

    private void AddEthernetSpeedSample(
        double downloadBitsPerSecond,
        double uploadBitsPerSecond)
    {
        ethernetDownloadSamples.Add(Math.Max(0, downloadBitsPerSecond));
        ethernetUploadSamples.Add(Math.Max(0, uploadBitsPerSecond));

        if (ethernetDownloadSamples.Count > NetworkSpeedGraphSampleCount)
        {
            ethernetDownloadSamples.RemoveAt(0);
            ethernetUploadSamples.RemoveAt(0);
        }

        DrawNetworkSpeedGraph();
    }

    private void ResetWifiSpeedGraph()
    {
        wifiDownloadSamples.Clear();
        wifiUploadSamples.Clear();
        DrawNetworkSpeedGraph();
    }

    private void ResetEthernetSpeedGraph()
    {
        ethernetDownloadSamples.Clear();
        ethernetUploadSamples.Clear();
        DrawNetworkSpeedGraph();
    }

    private void ResetNetworkSpeedGraph()
    {
        wifiDownloadSamples.Clear();
        wifiUploadSamples.Clear();
        ethernetDownloadSamples.Clear();
        ethernetUploadSamples.Clear();
        DrawNetworkSpeedGraph();
    }

    private void DrawNetworkSpeedGraph()
    {
        if (WifiDownloadGraph == null ||
            WifiUploadGraph == null ||
            EthernetDownloadGraph == null ||
            EthernetUploadGraph == null ||
            NetworkSpeedGraphCanvas == null)
            return;

        double width = NetworkSpeedGraphCanvas.ActualWidth;
        double height = NetworkSpeedGraphCanvas.ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        double maximumSpeed = new[]
        {
            wifiDownloadSamples.DefaultIfEmpty(0).Max(),
            wifiUploadSamples.DefaultIfEmpty(0).Max(),
            ethernetDownloadSamples.DefaultIfEmpty(0).Max(),
            ethernetUploadSamples.DefaultIfEmpty(0).Max()
        }.Max();
        maximumSpeed = Math.Max(1_000_000, maximumSpeed);
        WifiDownloadGraph.Points = CreateGraphPoints(
            wifiDownloadSamples,
            width,
            height,
            maximumSpeed);
        WifiUploadGraph.Points = CreateGraphPoints(
            wifiUploadSamples,
            width,
            height,
            maximumSpeed);
        EthernetDownloadGraph.Points = CreateGraphPoints(
            ethernetDownloadSamples,
            width,
            height,
            maximumSpeed);
        EthernetUploadGraph.Points = CreateGraphPoints(
            ethernetUploadSamples,
            width,
            height,
            maximumSpeed);
    }

    private static PointCollection CreateGraphPoints(
        IReadOnlyList<double> samples,
        double width,
        double height,
        double maximumSpeed)
    {
        PointCollection points = new();
        const double verticalPadding = 3;

        for (int index = 0; index < samples.Count; index++)
        {
            double horizontalPosition = samples.Count == 1
                ? width
                : index * width / (samples.Count - 1);
            double normalizedSpeed = Math.Clamp(
                samples[index] / maximumSpeed,
                0,
                1);
            double verticalPosition =
                height - verticalPadding -
                normalizedSpeed * (height - verticalPadding * 2);
            points.Add(new Point(horizontalPosition, verticalPosition));
        }

        return points;
    }

    private void NetworkSpeedGraphCanvas_SizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        DrawNetworkSpeedGraph();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        timer.Stop();
        warningTestTimer.Stop();
        warningPopupTimer.Stop();
        warningPopupPulseTimer.Stop();
        webcamPreviewCancellation?.Cancel();
        incomingPingMonitorCancellation?.Cancel();
        incomingPingMonitorCancellation?.Dispose();
        incomingPingMonitorCancellation = null;
        RestoreFanControls();
        routerHttpClient?.Dispose();
        computer.Close();
    }

    private void RestoreFanControls()
    {
        foreach (FanControlEntry entry in softwareControlledFans.Values)
        {
            try
            {
                entry.Control.SetDefault();
            }
            catch (Exception ex) when (
                ex is InvalidOperationException or
                UnauthorizedAccessException or
                Win32Exception or
                NotSupportedException)
            {
                Debug.WriteLine(
                    $"Could not restore automatic control for {entry.DisplayName}: {ex.Message}");
            }
        }

        softwareControlledFans.Clear();
    }

    private void RefreshTaskManager()
    {
        try
        {
            var rows = new List<(string Name, int Id, long MemoryBytes, int Threads, string? RiskReason)>();
            suspiciousProcessWarnings.Clear();

            foreach (Process process in Process.GetProcesses())
            {
                try
                {
                    string? processPath = GetProcessPath(process);
                    string? riskReason = GetSuspiciousProcessReason(
                        process.ProcessName,
                        processPath);
                    if (riskReason is not null)
                    {
                        string threatLevel = SuspiciousProcessNames.Contains(
                            process.ProcessName)
                            ? "CRITICAL"
                            : "HIGH";
                        suspiciousProcessWarnings.Add(
                            $"[{threatLevel}] Suspicious process heuristic: " +
                            $"{process.ProcessName} (PID {process.Id}). " +
                            $"Reason: {riskReason}. " +
                            "Review it in Task Manager; this is not antivirus confirmation.");
                    }

                    rows.Add((
                        process.ProcessName,
                        process.Id,
                        process.WorkingSet64,
                        process.Threads.Count,
                        riskReason));
                }
                catch (InvalidOperationException)
                {
                }
                catch (Win32Exception)
                {
                }
                finally
                {
                    process.Dispose();
                }
            }

            List<(string Name, int Id, long MemoryBytes, int Threads, string? RiskReason)> topRows =
                rows.OrderByDescending(row => row.MemoryBytes).Take(15).ToList();

            StringBuilder list = new();
            list.AppendLine("PROCESS                         PID       MEMORY   STATUS");
            list.AppendLine("-------------------------------------------------------");
            foreach ((string name, int id, long memoryBytes, int threads, string? riskReason) in topRows)
            {
                double memoryMegabytes = memoryBytes / (1024d * 1024d);
                list.Append(name.Length > 25
                        ? name[..25]
                        : name.PadRight(25))
                    .Append(id.ToString("D6").PadLeft(8))
                    .Append(memoryMegabytes >= 1024
                        ? $"  {memoryMegabytes / 1024:F1} GB"
                        : $"  {memoryMegabytes:F0} MB")
                    .Append(riskReason is null
                        ? $"  Normal ({threads} threads)"
                        : $"  WARNING: {riskReason}")
                    .AppendLine();
            }

            TaskManagerListText.Text = list.ToString().TrimEnd();
            TaskManagerStatusText.Text =
                $"{rows.Count} processes | " +
                $"{suspiciousProcessWarnings.Count} suspicious heuristic match(es) | " +
                $"Updated {DateTime.Now:hh:mm:ss tt}";
            UpdateWarnings(latestCpuTemperature, latestGpuTemperature);

            DateTime now = DateTime.Now;
            if (now >= nextTaskManagerHistoryCapture)
            {
                string snapshot = now.ToString("yyyy-MM-dd hh:mm:ss tt") +
                    Environment.NewLine +
                    string.Join(
                        " | ",
                        topRows.Take(5).Select(row =>
                            $"{row.Name} ({row.MemoryBytes / (1024d * 1024d):F0} MB)"));
                taskManagerHistory.Insert(0, snapshot);
                while (taskManagerHistory.Count > 20)
                    taskManagerHistory.RemoveAt(taskManagerHistory.Count - 1);

                UpdateTaskManagerHistoryText();
                nextTaskManagerHistoryCapture = now.AddSeconds(10);
            }
        }
        catch (Exception ex) when (
            ex is UnauthorizedAccessException or
            InvalidOperationException or
            Win32Exception)
        {
            TaskManagerStatusText.Text = "Unable to read process information.";
            TaskManagerListText.Text = ex.Message;
        }
    }

    private static string? GetProcessPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (Win32Exception)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static string? GetSuspiciousProcessReason(
        string processName,
        string? processPath)
    {
        if (SuspiciousProcessNames.Contains(processName))
            return "name matches a high-risk administration or credential-tool heuristic";

        if (string.IsNullOrWhiteSpace(processPath))
            return null;

        string fullPath = processPath.Trim();
        string tempPath = Path.GetTempPath();
        string downloadsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");
        string appDataTempPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Temp");

        if (IsPathUnder(fullPath, tempPath))
            return "executable is running from the temporary folder";

        if (IsPathUnder(fullPath, appDataTempPath))
            return "executable is running from an application temp folder";

        if (IsPathUnder(fullPath, downloadsPath))
            return "executable is running from the Downloads folder";

        return null;
    }

    private static bool IsPathUnder(string filePath, string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return false;

        string normalizedFolder = Path.GetFullPath(folderPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedFile = Path.GetFullPath(filePath);
        return normalizedFile.StartsWith(
            normalizedFolder + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateTaskManagerHistoryText()
    {
        TaskManagerHistoryText.Text = taskManagerHistory.Count > 0
            ? string.Join(Environment.NewLine + Environment.NewLine, taskManagerHistory)
            : "No history captured yet.";
    }

    private void TaskManagerPauseButton_Click(object sender, RoutedEventArgs e)
    {
        taskManagerPaused = !taskManagerPaused;
        TaskManagerPauseButton.Content = taskManagerPaused ? "Resume" : "Pause";
        TaskManagerStatusText.Text = taskManagerPaused
            ? "Paused - process refresh stopped"
            : $"Resumed - updated {DateTime.Now:hh:mm:ss tt}";
    }

    private void TaskManagerHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        taskManagerHistoryVisible = !taskManagerHistoryVisible;
        TaskManagerListScrollViewer.Visibility =
            taskManagerHistoryVisible ? Visibility.Collapsed : Visibility.Visible;
        TaskManagerHistoryScrollViewer.Visibility =
            taskManagerHistoryVisible ? Visibility.Visible : Visibility.Collapsed;
        TaskManagerHistoryButton.Content =
            taskManagerHistoryVisible ? "Live" : "History";
        UpdateTaskManagerHistoryText();
    }

    private void UpdateStats(object? sender, EventArgs e)
    {
        UpdateClock();
        if (!taskManagerPaused)
            RefreshTaskManager();

        foreach (IHardware hardware in computer.Hardware)
            UpdateHardware(hardware);

        List<IHardware> hardwareItems = computer.Hardware
            .SelectMany(EnumerateHardware)
            .ToList();
        CpuTemperatureReading? cpuTemperature =
            FindCpuTemperatureReading(hardwareItems);
        ISensor? cpuLoad = FindSensor(
            hardwareItems,
            hardware => hardware.HardwareType == HardwareType.Cpu,
            SensorType.Load,
            "total");
        ISensor? gpuTemperature = FindSensor(
            hardwareItems,
            hardware => hardware.HardwareType.ToString().StartsWith(
                "Gpu",
                StringComparison.OrdinalIgnoreCase),
            SensorType.Temperature,
            "core");
        ISensor? gpuLoad = FindSensor(
            hardwareItems,
            hardware => hardware.HardwareType.ToString().StartsWith(
                "Gpu",
                StringComparison.OrdinalIgnoreCase),
            SensorType.Load,
            "core");

        CpuTemperatureText.Text = cpuTemperature is null
            ? "CPU Temp: N/A (sensor unavailable)"
            : FormatSensor(
                cpuTemperature.DisplayLabel,
                cpuTemperature.Sensor,
                "°C",
                "F1");
        UpdateCpuTemperatureBar(
            cpuTemperature?.Sensor.Value,
            cpuTemperature?.WarningThreshold);
        CpuLoadText.Text = FormatSensor("CPU Load", cpuLoad, "%", "F0");
        UpdateCpuLoadBar(cpuLoad?.Value);
        GpuTempText.Text = FormatSensor("GPU Temp", gpuTemperature, "°C", "F1");
        UpdateGpuTemperatureBar(gpuTemperature?.Value);
        GpuLoadText.Text = FormatSensor("GPU Load", gpuLoad, "%", "F0");
        UpdateGpuLoadBar(gpuLoad?.Value);
        latestCpuTemperature = cpuTemperature?.Sensor.Value;
        latestCpuTemperatureWarningLabel = cpuTemperature?.WarningLabel;
        latestCpuTemperatureWarningThreshold =
            cpuTemperature?.WarningThreshold;
        latestGpuTemperature = gpuTemperature?.Value;
        UpdateWarnings(latestCpuTemperature, latestGpuTemperature);
        DrainIncomingPingAlerts();
        UpdateFanSpeeds(hardwareItems);
        UpdateThermalMap(hardwareItems);
        UpdateNetworkStats();
        PublishAssistantTelemetry();
        if (DateTime.UtcNow >= nextWifiDevicesRefresh)
        {
            _ = RefreshWifiDevicesAsync(false);
            nextWifiDevicesRefresh = DateTime.UtcNow + WifiDevicesRefreshInterval;
        }
        if (DateTime.UtcNow >= nextSecurityStatusRefresh)
        {
            _ = RefreshWindowsSecurityStatusAsync();
            nextSecurityStatusRefresh =
                DateTime.UtcNow + SecurityStatusRefreshInterval;
        }
        if (DateTime.UtcNow >= nextSignalTraceRefresh)
        {
            _ = RefreshSignalTraceAsync();
            nextSignalTraceRefresh =
                DateTime.UtcNow + SignalTraceRefreshInterval;
        }
        if (DateTime.UtcNow >= nextNetwatchRefresh)
        {
            _ = RefreshNetwatchAsync();
            nextNetwatchRefresh =
                DateTime.UtcNow + NetwatchRefreshInterval;
        }
        if (DateTime.UtcNow >= nextSystemIntegrityRefresh)
        {
            _ = RefreshSystemIntegrityAsync();
            nextSystemIntegrityRefresh =
                DateTime.UtcNow + SystemIntegrityRefreshInterval;
        }
        UpdateSystemMemory();

        double appRamMb =
            Process.GetCurrentProcess().WorkingSet64 /
            1024d / 1024d;

        AppRamText.Text =
            $"App RAM: {appRamMb:F0} MB";

        if (DateTime.UtcNow >= nextStorageRefresh)
        {
            UpdateStorageBars();
            nextStorageRefresh = DateTime.UtcNow + StorageRefreshInterval;
        }

        TimeSpan uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        UpTimeText.Text =
            $"Uptime: {uptime.Days}d {uptime.Hours}h {uptime.Minutes}m";
    }

    private void UpdateStorageBars()
    {
        HashSet<string> activeDrives = new(StringComparer.OrdinalIgnoreCase);

        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed)
                continue;

            activeDrives.Add(drive.Name);
            StorageBarRow row = GetStorageBarRow(drive.Name);
            row.Container.Visibility = Visibility.Visible;

            try
            {
                if (!drive.IsReady)
                {
                    SetStorageUnavailable(row, drive.Name);
                    continue;
                }

                long totalBytes = drive.TotalSize;
                long freeBytes = drive.AvailableFreeSpace;
                if (totalBytes <= 0)
                {
                    SetStorageUnavailable(row, drive.Name);
                    continue;
                }

                double usedPercent =
                    (totalBytes - freeBytes) / (double)totalBytes * 100;
                row.Label.Text =
                    $"{drive.Name} {usedPercent:F0}% used | {FormatStorageSize(freeBytes)} free";
                row.Bar.Value = Math.Clamp(usedPercent, 0, 100);
            }
            catch (IOException)
            {
                SetStorageUnavailable(row, drive.Name);
            }
            catch (UnauthorizedAccessException)
            {
                SetStorageUnavailable(row, drive.Name);
            }
        }

        foreach (KeyValuePair<string, StorageBarRow> entry in storageBars)
        {
            if (!activeDrives.Contains(entry.Key))
                entry.Value.Container.Visibility = Visibility.Collapsed;
        }
    }

    private StorageBarRow GetStorageBarRow(string driveName)
    {
        if (storageBars.TryGetValue(driveName, out StorageBarRow? existingRow))
            return existingRow;

        StackPanel container = new()
        {
            Margin = new Thickness(0, 1, 0, 1)
        };
        TextBlock label = new()
        {
            Foreground = Brushes.White,
            FontSize = 12
        };
        ProgressBar bar = new()
        {
            Minimum = 0,
            Maximum = 100,
            Height = 8,
            Background = new SolidColorBrush(Color.FromRgb(51, 51, 51))
        };
        bar.SetResourceReference(
            ProgressBar.ForegroundProperty,
            "ThemeAccentBrush");

        container.Children.Add(label);
        container.Children.Add(bar);
        StorageBarsPanel.Children.Add(container);

        StorageBarRow row = new(container, label, bar);
        storageBars.Add(driveName, row);
        return row;
    }

    private static void SetStorageUnavailable(StorageBarRow row, string driveName)
    {
        row.Label.Text = $"{driveName} unavailable";
        row.Bar.Value = 0;
    }

    private static string FormatStorageSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double size = bytes;
        int unitIndex = 0;

        while (size >= 1024 && unitIndex < units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }

        return $"{size:F1} {units[unitIndex]}";
    }

    private void UpdateCpuLoadBar(float? load)
    {
        if (load is not float value || !float.IsFinite(value))
        {
            CpuLoadBar.IsIndeterminate = true;
            return;
        }

        CpuLoadBar.IsIndeterminate = false;
        CpuLoadBar.Value = Math.Clamp(value, 0, 100);
    }

    private void UpdateCpuTemperatureBar(
        float? temperature,
        double? warningThreshold)
    {
        if (temperature is not float value ||
            !float.IsFinite(value) ||
            value < 0 ||
            value > 150)
        {
            CpuTemperatureBar.Visibility = Visibility.Visible;
            CpuTemperatureBar.IsEnabled = false;
            CpuTemperatureBar.Value = 0;
            CpuTemperatureBar.Foreground = Brushes.Gray;
            return;
        }

        CpuTemperatureBar.Visibility = Visibility.Visible;
        CpuTemperatureBar.IsEnabled = true;
        CpuTemperatureBar.Value = Math.Clamp(value, 0, 100);
        if (warningThreshold is double threshold && value >= threshold)
            CpuTemperatureBar.Foreground = Brushes.OrangeRed;
        else
            CpuTemperatureBar.SetResourceReference(
                ProgressBar.ForegroundProperty,
                "ThemeAccentBrush");
    }

    private void UpdateGpuTemperatureBar(float? temperature)
    {
        if (temperature is not float value || !float.IsFinite(value))
        {
            GpuTempBar.Visibility = Visibility.Collapsed;
            GpuTempMinMaxText.Text = gpuTemperatureMinimum.HasValue
                ? $"Min: {gpuTemperatureMinimum:F1}°C  Max: {gpuTemperatureMaximum:F1}°C"
                : "Min: --°C  Max: --°C";
            return;
        }

        gpuTemperatureMinimum = gpuTemperatureMinimum.HasValue
            ? Math.Min(gpuTemperatureMinimum.Value, value)
            : value;
        gpuTemperatureMaximum = gpuTemperatureMaximum.HasValue
            ? Math.Max(gpuTemperatureMaximum.Value, value)
            : value;

        GpuTempBar.Visibility = Visibility.Visible;
        GpuTempBar.Value = Math.Clamp(value, 0, GpuTemperatureMaximum);
        GpuTempMinMaxText.Text =
            $"Min: {gpuTemperatureMinimum:F1}°C  Max: {gpuTemperatureMaximum:F1}°C";

        bool isNearMaximum = value >= GpuTemperatureWarningThreshold;
        if (isNearMaximum)
            GpuTempBar.Foreground = Brushes.OrangeRed;
        else
            GpuTempBar.SetResourceReference(
                ProgressBar.ForegroundProperty,
                "ThemeAccentBrush");
    }

    private void UpdateGpuLoadBar(float? load)
    {
        if (load is not float value || !float.IsFinite(value))
        {
            GpuLoadBar.Visibility = Visibility.Collapsed;
            return;
        }

        GpuLoadBar.Visibility = Visibility.Visible;
        GpuLoadBar.Value = Math.Clamp(value, 0, 100);
    }

    private void TrackNetworkDevices(
        IEnumerable<(string Address, string Details)> devices)
    {
        List<(string Address, string Details)> currentDevices = devices.ToList();
        if (!networkDeviceBaselineEstablished)
        {
            foreach ((string address, _) in currentDevices)
                observedNetworkAddresses.Add(address);

            networkDeviceBaselineEstablished = true;
            return;
        }

        foreach ((string address, string details) in currentDevices)
        {
            if (observedNetworkAddresses.Add(address))
                newNetworkDeviceDetails[address] = details;
        }
    }

    private void UpdateWarnings(
        float? cpuTemperature,
        float? gpuTemperature)
    {
        if (warningTestActive)
            return;

        List<WarningItem> activeWarnings = new();

        if (latestCpuTemperatureWarningLabel is string temperatureLabel &&
            latestCpuTemperatureWarningThreshold is double temperatureThreshold)
        {
            AddTemperatureWarning(
                activeWarnings,
                temperatureLabel,
                cpuTemperature,
                temperatureThreshold);
        }
        AddTemperatureWarning(
            activeWarnings,
            "GPU",
            gpuTemperature,
            GpuTemperatureWarningThreshold);

        foreach (KeyValuePair<string, string> device in newNetworkDeviceDetails
                     .OrderBy(device => device.Key, StringComparer.OrdinalIgnoreCase))
        {
            activeWarnings.Add(new WarningItem(
                $"network-device:{device.Key}",
                $"[MEDIUM] New device/IP since first scan: {device.Value}. " +
                "Reason: this address was not present in the initial network snapshot."));
        }

        foreach (IncomingPingAlert pingAlert in incomingPingAlerts
                     .OrderByDescending(alert => alert.FirstSeen)
                     .Take(8))
        {
            activeWarnings.Add(new WarningItem(
                $"ping:{pingAlert.Address}:{pingAlert.Classification}",
                $"[MEDIUM] Inbound ping probe from {pingAlert.Address} " +
                $"[{pingAlert.Classification}] at {pingAlert.FirstSeen:HH:mm:ss}. " +
                "Reason: an inbound network probe was observed. " +
                "A ping alone does not confirm intrusion."));
        }

        foreach (string processWarning in suspiciousProcessWarnings.Take(8))
            activeWarnings.Add(new WarningItem(
                $"process:{processWarning}",
                processWarning));

        HashSet<string> activeKeys = activeWarnings
            .Select(warning => warning.Key)
            .ToHashSet(StringComparer.Ordinal);
        alertedWarningKeys.RemoveWhere(key => !activeKeys.Contains(key));
        dismissedWarningKeys.RemoveWhere(key => !activeKeys.Contains(key));

        List<WarningItem> visibleWarnings = activeWarnings
            .Where(warning => !dismissedWarningKeys.Contains(warning.Key))
            .ToList();

        UpdateHudAlertSummary(visibleWarnings.Count);
        if (visibleWarnings.Count == 0)
        {
            WarningsText.Text = "No active warnings.";
            WarningsText.SetResourceReference(
                TextBlock.ForegroundProperty,
                "ThemeAccentBrush");
            WarningCard.SetResourceReference(
                Border.BorderBrushProperty,
                "ThemeAccentBrush");
            HideWarningPopup();
            return;
        }

        WarningsText.Text = string.Join(
            Environment.NewLine,
            visibleWarnings.Select(warning => warning.Text));
        WarningsText.Foreground = Brushes.OrangeRed;
        WarningCard.BorderBrush = Brushes.OrangeRed;
        ShowWarningPopup(visibleWarnings);
    }

    private void ShowWarningPopup(IReadOnlyList<WarningItem> warnings)
    {
        WarningItem? selectedWarning = warnings
            .Where(warning => !dismissedWarningKeys.Contains(warning.Key))
            .Where(warning => !alertedWarningKeys.Contains(warning.Key))
            .OrderByDescending(warning =>
            {
                if (warning.Text.StartsWith("[CRITICAL]", StringComparison.Ordinal))
                    return 3;
                if (warning.Text.StartsWith("[HIGH]", StringComparison.Ordinal))
                    return 2;
                if (warning.Text.StartsWith("[MEDIUM]", StringComparison.Ordinal))
                    return 1;
                return 0;
            })
            .FirstOrDefault();

        if (selectedWarning is null)
            return;

        alertedWarningKeys.Add(selectedWarning.Key);
        currentWarningKey = selectedWarning.Key;
        string selectedWarningText = selectedWarning.Text;

        int closingBracket = selectedWarningText.IndexOf(']');
        string level = closingBracket > 1
            ? selectedWarningText[1..closingBracket]
            : "MEDIUM";
        string details = closingBracket >= 0
            ? selectedWarningText[(closingBracket + 1)..].TrimStart()
            : selectedWarningText;

        if (string.Equals(lastWarningPopupText, details, StringComparison.Ordinal))
            return;

        lastWarningPopupText = details;
        WarningPopupLevelText.Text = $"THREAT LEVEL: {level}";
        WarningPopupLevelText.Foreground =
            level == "CRITICAL" ? Brushes.OrangeRed :
            level == "HIGH" ? Brushes.Orange :
            Brushes.Gold;
        int reasonStart = details.IndexOf(
            "Reason:",
            StringComparison.OrdinalIgnoreCase);
        WarningPopupText.Text = reasonStart >= 0
            ? details[..reasonStart].TrimEnd()
            : details;
        WarningPopupReasonText.Text = reasonStart >= 0
            ? details[(reasonStart + "Reason:".Length)..].Trim()
            : "No additional reason was provided.";
        BeginWarningTheme();
        WarningPopupBorder.Visibility = Visibility.Visible;
        warningPulseBright = true;
        WarningPulseLight.Opacity = 1;
        warningPopupPulseTimer.Start();
        warningPopupTimer.Stop();
        warningPopupTimer.Start();
    }

    private void HideWarningPopup()
    {
        warningPopupTimer.Stop();
        warningPopupPulseTimer.Stop();
        WarningPulseLight.Opacity = 0;
        WarningPopupBorder.Visibility = Visibility.Collapsed;
        RestoreWarningTheme();
        lastWarningPopupText = null;
        currentWarningKey = null;
    }

    private void WarningPopupTimer_Tick(object? sender, EventArgs e)
    {
        HideWarningPopup();
    }

    private void WarningPopupPulseTimer_Tick(object? sender, EventArgs e)
    {
        warningPulseBright = !warningPulseBright;
        WarningPulseLight.Opacity = warningPulseBright ? 1 : 0.18;
    }

    private void BeginWarningTheme()
    {
        if (!warningThemeActive)
        {
            warningOriginalBackground = Background;
            warningOriginalAccentBrush = Resources["ThemeAccentBrush"];
            warningOriginalAccentColor = Resources["ThemeAccentColor"];
            warningOriginalCardBackgroundBrush =
                Resources["ThemeCardBackgroundBrush"];
            warningOriginalHeaderBrush = Resources["ThemeHeaderBrush"];
            warningThemeActive = true;
        }

        ApplyWarningTheme();
    }

    private void ApplyWarningTheme()
    {
        Background = new SolidColorBrush(Color.FromRgb(18, 3, 7));
        Resources["ThemeAccentBrush"] =
            new SolidColorBrush(Color.FromRgb(255, 35, 74));
        Resources["ThemeAccentColor"] = Color.FromRgb(255, 35, 74);
        Resources["ThemeCardBackgroundBrush"] =
            new SolidColorBrush(Color.FromRgb(28, 11, 16));
        Resources["ThemeHeaderBrush"] =
            new SolidColorBrush(Color.FromRgb(255, 69, 105));
    }

    private void RestoreWarningTheme()
    {
        if (!warningThemeActive)
            return;

        if (warningOriginalBackground is not null)
            Background = warningOriginalBackground;
        if (warningOriginalAccentBrush is not null)
            Resources["ThemeAccentBrush"] = warningOriginalAccentBrush;
        if (warningOriginalAccentColor is not null)
            Resources["ThemeAccentColor"] = warningOriginalAccentColor;
        if (warningOriginalCardBackgroundBrush is not null)
            Resources["ThemeCardBackgroundBrush"] =
                warningOriginalCardBackgroundBrush;
        if (warningOriginalHeaderBrush is not null)
            Resources["ThemeHeaderBrush"] = warningOriginalHeaderBrush;

        warningThemeActive = false;
    }

    private void CloseWarningPopup_Click(object sender, RoutedEventArgs e)
    {
        if (currentWarningKey is string warningKey)
            dismissedWarningKeys.Add(warningKey);

        HideWarningPopup();
        if (warningTestActive)
        {
            warningTestActive = false;
            warningTestTimer.Stop();
        }
        UpdateWarnings(latestCpuTemperature, latestGpuTemperature);
    }

    private void TestWarningsButton_Click(object sender, RoutedEventArgs e)
    {
        warningTestActive = true;
        warningTestTimer.Stop();
        WarningsText.Text =
            "[CRITICAL] TEST ONLY: GPU temperature: 90.0°C (warning at 85°C). " +
            "Reason: the configured GPU temperature threshold was exceeded." +
            Environment.NewLine +
            "[MEDIUM] TEST ONLY: New device/IP since first scan: 192.0.2.25 | Example device. " +
            "Reason: this test address was not present in the initial network snapshot.";
        WarningsText.Foreground = Brushes.OrangeRed;
        WarningCard.BorderBrush = Brushes.OrangeRed;
        UpdateHudAlertSummary(2);
        ShowWarningPopup(new[]
        {
            new WarningItem(
                "test:gpu-temperature",
                "[CRITICAL] TEST ONLY: GPU temperature: 90.0°C (warning at 85°C). " +
                "Reason: the configured GPU temperature threshold was exceeded."),
            new WarningItem(
                "test:new-device",
                "[MEDIUM] TEST ONLY: New device/IP since first scan: 192.0.2.25 | Example device. " +
                "Reason: this test address was not present in the initial network snapshot.")
        });
        warningTestTimer.Start();
    }

    private async void ToggleWebcamPreview_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (webcamPreviewCancellation is not null)
        {
            WebcamStatusText.Text = "Stopping webcam preview...";
            WebcamPreviewButton.IsEnabled = false;
            webcamPreviewCancellation.Cancel();
            return;
        }

        if (WebcamCameraComboBox.SelectedItem is not ComboBoxItem selectedCamera ||
            !int.TryParse(selectedCamera.Tag?.ToString(), out int cameraIndex))
        {
            WebcamStatusText.Text = "Select a camera before starting the preview.";
            WebcamStatusText.Foreground = Brushes.OrangeRed;
            return;
        }

        CancellationTokenSource cancellation = new();
        webcamPreviewCancellation = cancellation;
        Volatile.Write(ref webcamRequestedCameraIndex, cameraIndex);
        WebcamPreviewButton.Content = "STOP CAMERA";
        WebcamStatusText.Text = $"Opening {selectedCamera.Content}...";
        WebcamStatusText.Foreground = Brushes.White;
        WebcamPreviewPlaceholderText.Text = "Opening camera...";
        WebcamPreviewPlaceholderText.Visibility = Visibility.Visible;

        bool failed = false;
        try
        {
            await Task.Run(
                () => CaptureWebcamPreview(cancellation.Token),
                cancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (
            exception is OpenCVException or
                DllNotFoundException or
                BadImageFormatException or
                InvalidOperationException or
                ArgumentException or
                TypeInitializationException or
                ExternalException or
                UnauthorizedAccessException)
        {
            failed = true;
            WebcamStatusText.Text =
                $"Could not start webcam preview: {exception.Message}";
            WebcamStatusText.Foreground = Brushes.OrangeRed;
        }
        finally
        {
            if (ReferenceEquals(webcamPreviewCancellation, cancellation))
            {
                webcamPreviewCancellation = null;
                cancellation.Dispose();
                WebcamPreviewButton.Content = "START CAMERA";
                WebcamPreviewButton.IsEnabled = true;
                WebcamPreviewImage.Source = null;
                WebcamPreviewImage.Visibility = Visibility.Collapsed;
                WebcamPreviewPlaceholderText.Visibility = Visibility.Visible;
                if (failed)
                {
                    WebcamPreviewPlaceholderText.Text =
                        "Webcam preview is unavailable.";
                }
                else
                {
                    WebcamPreviewPlaceholderText.Text =
                        "Camera preview will appear here.";
                    WebcamStatusText.Text = "Webcam preview stopped.";
                    WebcamStatusText.Foreground = Brushes.LightGray;
                }
            }
        }
    }

    private void CaptureWebcamPreview(
        CancellationToken cancellationToken)
    {
        using VideoCapture capture = new();
        using Mat frame = new();
        using Mat convertedFrame = new();
        int activeCameraIndex = -1;
        int consecutiveReadFailures = 0;
        bool hasShownFrame = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            int requestedCameraIndex =
                Volatile.Read(ref webcamRequestedCameraIndex);
            if (requestedCameraIndex != activeCameraIndex)
            {
                capture.Release();
                bool opened = capture.Open(
                    requestedCameraIndex,
                    VideoCaptureAPIs.MSMF);
                if (!opened)
                {
                    capture.Release();
                    opened = capture.Open(
                        requestedCameraIndex,
                        VideoCaptureAPIs.DSHOW);
                }
                if (!opened)
                {
                    throw new InvalidOperationException(
                        $"Camera {requestedCameraIndex + 1} (device index {requestedCameraIndex}) could not be opened. Check camera availability and Windows privacy permissions.");
                }

                capture.Set(VideoCaptureProperties.FrameWidth, 640);
                capture.Set(VideoCaptureProperties.FrameHeight, 480);
                activeCameraIndex = requestedCameraIndex;
                consecutiveReadFailures = 0;
                hasShownFrame = false;
            }

            if (!capture.Read(frame) || frame.Empty())
            {
                consecutiveReadFailures++;
                if (consecutiveReadFailures >= 10)
                {
                    throw new InvalidOperationException(
                        "The webcam opened but did not provide a video frame.");
                }

                cancellationToken.WaitHandle.WaitOne(100);
                continue;
            }

            consecutiveReadFailures = 0;
            Mat previewFrame;
            switch (frame.Channels())
            {
                case 1:
                    Cv2.CvtColor(
                        frame,
                        convertedFrame,
                        ColorConversionCodes.GRAY2BGR);
                    previewFrame = convertedFrame;
                    break;
                case 3:
                    previewFrame = frame;
                    break;
                case 4:
                    Cv2.CvtColor(
                        frame,
                        convertedFrame,
                        ColorConversionCodes.BGRA2BGR);
                    previewFrame = convertedFrame;
                    break;
                default:
                    throw new InvalidOperationException(
                        "The webcam returned an unsupported image format.");
            }

            int stride = checked((int)previewFrame.Step());
            byte[] pixels = new byte[checked(stride * previewFrame.Rows)];
            Marshal.Copy(previewFrame.Data, pixels, 0, pixels.Length);
            BitmapSource bitmap = BitmapSource.Create(
                previewFrame.Cols,
                previewFrame.Rows,
                96,
                96,
                PixelFormats.Bgr24,
                null,
                pixels,
                stride);
            bitmap.Freeze();

            bool reportLiveStatus = !hasShownFrame;
            int displayedCameraIndex = activeCameraIndex;
            hasShownFrame = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                    return;

                WebcamPreviewImage.Source = bitmap;
                WebcamPreviewImage.Visibility = Visibility.Visible;
                WebcamPreviewPlaceholderText.Visibility = Visibility.Collapsed;
                if (reportLiveStatus)
                {
                    WebcamStatusText.Text =
                        $"Live preview from Camera {displayedCameraIndex + 1}. Video is not recorded or stored.";
                    WebcamStatusText.Foreground =
                        new SolidColorBrush(Color.FromRgb(85, 255, 155));
                }
            }));
            cancellationToken.WaitHandle.WaitOne(15);
        }
    }

    private void WebcamCameraComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (WebcamCameraComboBox.SelectedItem is not ComboBoxItem selectedCamera ||
            !int.TryParse(selectedCamera.Tag?.ToString(), out int cameraIndex))
            return;

        Volatile.Write(ref webcamRequestedCameraIndex, cameraIndex);
        WebcamStatusText.Text = webcamPreviewCancellation is null
            ? $"{selectedCamera.Content} selected. Press Start to show its preview."
            : $"Switching preview to {selectedCamera.Content}...";
        WebcamStatusText.Foreground = Brushes.LightGray;
        if (webcamPreviewCancellation is not null)
        {
            WebcamPreviewImage.Source = null;
            WebcamPreviewImage.Visibility = Visibility.Collapsed;
            WebcamPreviewPlaceholderText.Text =
                $"Switching to {selectedCamera.Content}...";
            WebcamPreviewPlaceholderText.Visibility = Visibility.Visible;
        }
    }

    private void WarningTestTimer_Tick(object? sender, EventArgs e)
    {
        warningTestTimer.Stop();
        warningTestActive = false;
        UpdateWarnings(latestCpuTemperature, latestGpuTemperature);
    }

    private void UpdateHudAlertSummary(int alertCount)
    {
        HudAlertSummary.Text = $"ALERTS: {alertCount}";
        HudAlertSummary.Foreground = alertCount > 0
            ? Brushes.OrangeRed
            : new SolidColorBrush(Color.FromRgb(85, 255, 155));
    }

    private static void AddTemperatureWarning(
        ICollection<WarningItem> warnings,
        string sensorName,
        float? temperature,
        double threshold)
    {
        if (temperature is float value &&
            float.IsFinite(value) &&
            value >= threshold)
        {
            string threatLevel = value >= 90
                ? "CRITICAL"
                : "HIGH";
            warnings.Add(new WarningItem(
                $"temperature:{sensorName}",
                $"[{threatLevel}] {sensorName} temperature: {value:F1}°C " +
                $"(warning threshold {threshold:F0}°C). " +
                $"Reason: {sensorName} temperature exceeded the configured safety threshold."));
        }
    }

    private static string FormatDeviceDetails(string address, string name)
    {
        string normalizedName = name
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
        return string.IsNullOrWhiteSpace(normalizedName)
            ? address
            : $"{address} | {normalizedName}";
    }

    private static void UpdateHardware(IHardware hardware)
    {
        hardware.Update();
        foreach (IHardware subHardware in hardware.SubHardware)
            UpdateHardware(subHardware);
    }

    private static IEnumerable<IHardware> EnumerateHardware(IHardware hardware)
    {
        yield return hardware;

        foreach (IHardware subHardware in hardware.SubHardware)
        {
            foreach (IHardware nestedHardware in EnumerateHardware(subHardware))
                yield return nestedHardware;
        }
    }

    private static ISensor? FindCpuTemperatureSensor(
        IEnumerable<IHardware> hardwareItems)
    {
        ISensor? bestSensor = null;
        int bestScore = int.MinValue;

        foreach (IHardware hardware in hardwareItems)
        {
            if (hardware.HardwareType.ToString().StartsWith(
                    "Gpu",
                    StringComparison.OrdinalIgnoreCase))
                continue;

            bool isCpuHardware = IsCpuHardware(hardware);

            foreach (ISensor sensor in hardware.Sensors)
            {
                if (!IsUsableTemperatureSensor(sensor))
                    continue;

                string name = sensor.Name ?? string.Empty;
                bool explicitlyCpuNamed =
                    name.Contains("cpu", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("processor", StringComparison.OrdinalIgnoreCase);
                if (!isCpuHardware && !explicitlyCpuNamed)
                    continue;

                int score = isCpuHardware ? 1000 : 500;
                if (name.Contains("package", StringComparison.OrdinalIgnoreCase))
                    score += 120;
                else if (name.Contains("tctl", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("tdie", StringComparison.OrdinalIgnoreCase))
                    score += 110;
                else if (name.Contains("die", StringComparison.OrdinalIgnoreCase))
                    score += 100;
                else if (name.Contains("core max", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("max core", StringComparison.OrdinalIgnoreCase))
                    score += 90;
                else if (name.Contains("ccd", StringComparison.OrdinalIgnoreCase))
                    score += 80;
                else if (name.Contains("core", StringComparison.OrdinalIgnoreCase))
                    score += 70;
                else if (name.Contains("cpu", StringComparison.OrdinalIgnoreCase))
                    score += 60;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestSensor = sensor;
                }
            }
        }

        return bestSensor;
    }

    private static CpuTemperatureReading? FindCpuTemperatureReading(
        IEnumerable<IHardware> hardwareItems)
    {
        ISensor? sensor = FindCpuTemperatureSensor(hardwareItems);
        if (sensor is not null)
        {
            bool isCpuHardware = IsCpuHardware(sensor.Hardware);
            string source = $"{sensor.Hardware.Name} / {sensor.Name}";
            return new CpuTemperatureReading(
                sensor,
                isCpuHardware
                    ? $"CPU Temp ({source})"
                    : $"CPU Temp (CPU-labeled motherboard fallback: {source})",
                isCpuHardware ? "CPU" : "Motherboard fallback",
                CpuTemperatureWarningThreshold);
        }

        sensor = FindMotherboardTemperatureSensor(hardwareItems);
        if (sensor is not null)
        {
            return new CpuTemperatureReading(
                sensor,
                $"CPU Temp (motherboard fallback: {sensor.Hardware.Name} / {sensor.Name})",
                "Motherboard fallback",
                CpuTemperatureWarningThreshold);
        }

        sensor = FindAnyTemperatureSensor(hardwareItems);
        return sensor is null
            ? null
            : new CpuTemperatureReading(
                sensor,
                $"CPU Temp (other sensor fallback, not CPU: {sensor.Hardware.Name} / {sensor.Name})",
                null,
                null);
    }

    private static ISensor? FindMotherboardTemperatureSensor(
        IEnumerable<IHardware> hardwareItems)
    {
        ISensor? bestSensor = null;
        int bestScore = int.MinValue;

        foreach (IHardware hardware in hardwareItems)
        {
            if (!IsMotherboardHardware(hardware))
                continue;

            foreach (ISensor sensor in hardware.Sensors)
            {
                if (!IsUsableTemperatureSensor(sensor))
                    continue;

                string name = sensor.Name;
                int score = 10;
                if (name.Contains("motherboard", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("mainboard", StringComparison.OrdinalIgnoreCase))
                    score = 100;
                else if (name.Contains("system", StringComparison.OrdinalIgnoreCase))
                    score = 90;
                else if (name.Contains("chipset", StringComparison.OrdinalIgnoreCase))
                    score = 80;
                else if (name.Contains("cpu", StringComparison.OrdinalIgnoreCase))
                    score = 70;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestSensor = sensor;
                }
            }
        }

        return bestSensor;
    }

    private static ISensor? FindAnyTemperatureSensor(
        IEnumerable<IHardware> hardwareItems)
    {
        ISensor? bestSensor = null;
        int bestScore = int.MinValue;

        foreach (IHardware hardware in hardwareItems)
        {
            foreach (ISensor sensor in hardware.Sensors)
            {
                if (!IsUsableTemperatureSensor(sensor))
                    continue;

                string name = sensor.Name;
                bool isGpu = hardware.HardwareType.ToString().StartsWith(
                    "Gpu",
                    StringComparison.OrdinalIgnoreCase);
                int score = isGpu ? 0 : 20;
                if (name.Contains("system", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("ambient", StringComparison.OrdinalIgnoreCase))
                    score += 40;
                else if (name.Contains("board", StringComparison.OrdinalIgnoreCase))
                    score += 30;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestSensor = sensor;
                }
            }
        }

        return bestSensor;
    }

    private static bool IsCpuHardware(IHardware hardware) =>
        hardware.HardwareType == HardwareType.Cpu ||
        hardware.Name.Contains("cpu", StringComparison.OrdinalIgnoreCase) ||
        hardware.Name.Contains("processor", StringComparison.OrdinalIgnoreCase);

    private static bool IsMotherboardHardware(IHardware hardware)
    {
        string hardwareType = hardware.HardwareType.ToString();
        return hardwareType.Contains("Motherboard", StringComparison.OrdinalIgnoreCase) ||
               hardwareType.Contains("SuperIO", StringComparison.OrdinalIgnoreCase) ||
               hardware.Name.Contains("motherboard", StringComparison.OrdinalIgnoreCase) ||
               hardware.Name.Contains("mainboard", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUsableTemperatureSensor(ISensor sensor)
    {
        return sensor.SensorType == SensorType.Temperature &&
               sensor.Value is float value &&
               float.IsFinite(value) &&
               value > 0 &&
               value <= 150 &&
               !sensor.Name.Contains("distance", StringComparison.OrdinalIgnoreCase) &&
               !sensor.Name.Contains("tjmax", StringComparison.OrdinalIgnoreCase) &&
               !sensor.Name.Contains("limit", StringComparison.OrdinalIgnoreCase);
    }

    private static ISensor? FindSensor(
        IEnumerable<IHardware> hardwareItems,
        Func<IHardware, bool> hardwareFilter,
        SensorType sensorType,
        string preferredName)
    {
        ISensor? fallback = null;

        foreach (IHardware hardware in hardwareItems)
        {
            if (!hardwareFilter(hardware))
                continue;

            foreach (ISensor sensor in hardware.Sensors)
            {
                if (sensor.SensorType != sensorType || sensor.Value == null)
                    continue;

                if (sensor.Name.Contains(
                    preferredName,
                    StringComparison.OrdinalIgnoreCase))
                    return sensor;

                fallback ??= sensor;
            }
        }

        return fallback;
    }

    private void UpdateFanSpeeds(IEnumerable<IHardware> hardwareItems)
    {
        StringBuilder fanReadings = new();
        List<FanControlEntry> availableControls = new();
        HashSet<string> controlIds = new(StringComparer.Ordinal);
        Dictionary<string, int> fanCounts = new(StringComparer.Ordinal)
        {
            ["CPU"] = 0,
            ["CASE"] = 0,
            ["GPU"] = 0,
            ["BOARD/OTHER"] = 0
        };

        foreach (IHardware hardware in hardwareItems)
        {
            foreach (ISensor sensor in hardware.Sensors)
            {
                if (sensor.SensorType == SensorType.Fan &&
                    sensor.Value is float value &&
                    float.IsFinite(value) &&
                    value >= 0)
                {
                    string category = GetFanCategory(hardware, sensor.Name);
                    fanCounts[category]++;
                    fanReadings.Append('[')
                        .Append(category)
                        .Append("] ")
                        .Append(hardware.Name)
                        .Append(" - ")
                        .Append(sensor.Name)
                        .Append(": ")
                        .Append(value.ToString("F0"))
                        .AppendLine(" RPM");
                }

                if (sensor.SensorType is not (SensorType.Fan or SensorType.Control) ||
                    sensor.Control is not IControl control ||
                    !float.IsFinite(control.MinSoftwareValue) ||
                    !float.IsFinite(control.MaxSoftwareValue) ||
                    control.MaxSoftwareValue <= control.MinSoftwareValue)
                    continue;

                string id = control.Identifier.ToString();
                if (controlIds.Add(id))
                {
                    availableControls.Add(new FanControlEntry(
                        id,
                        $"[{GetFanCategory(hardware, sensor.Name)}] " +
                        $"{hardware.Name} - {sensor.Name}",
                        control));
                }
            }
        }

        string fanSummary =
            $"CPU: {fanCounts["CPU"]} | CASE: {fanCounts["CASE"]} | " +
            $"GPU: {fanCounts["GPU"]} | BOARD/OTHER: {fanCounts["BOARD/OTHER"]}";
        FanSpeedsText.Text = fanReadings.Length > 0
            ? $"{fanSummary}{Environment.NewLine}{Environment.NewLine}" +
              fanReadings.ToString().TrimEnd()
            : $"{fanSummary}{Environment.NewLine}" +
              "No RPM sensors were exposed by the CPU, GPU, or motherboard.";

        UpdateFanControlOptions(availableControls);
    }

    private static string GetFanCategory(IHardware hardware, string sensorName)
    {
        if (hardware.HardwareType == HardwareType.Cpu)
            return "CPU";

        if (hardware.HardwareType.ToString().StartsWith(
                "Gpu",
                StringComparison.OrdinalIgnoreCase))
            return "GPU";

        string name = sensorName
            .Replace('_', ' ')
            .Replace('-', ' ');
        if (name.Contains("cpu", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("processor", StringComparison.OrdinalIgnoreCase))
            return "CPU";

        if (name.Contains("gpu", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("graphics", StringComparison.OrdinalIgnoreCase))
            return "GPU";

        if (name.Contains("case", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("chassis", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("system fan", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("sys fan", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("cha fan", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("pump", StringComparison.OrdinalIgnoreCase))
            return "CASE";

        return "BOARD/OTHER";
    }

    private void UpdateFanControlOptions(List<FanControlEntry> availableControls)
    {
        bool controlsChanged =
            !fanControlOptionsInitialized ||
            !supportedFanControls.Select(control => control.Id)
                .SequenceEqual(
                    availableControls.Select(control => control.Id),
                    StringComparer.Ordinal);
        if (!controlsChanged)
            return;

        fanControlOptionsInitialized = true;
        isRefreshingFanControls = true;
        try
        {
            supportedFanControls = availableControls;
            FanControlComboBox.Items.Clear();

            foreach (FanControlEntry entry in supportedFanControls)
            {
                FanControlComboBox.Items.Add(new ComboBoxItem
                {
                    Content = entry.DisplayName,
                    Tag = entry
                });
            }

            FanControlComboBox.SelectedIndex =
                supportedFanControls.Count > 0 ? 0 : -1;
            bool hasControls = supportedFanControls.Count > 0;
            FanControlComboBox.IsEnabled = hasControls;
            FanControlSlider.IsEnabled = hasControls;
            SetFanSpeedButton.IsEnabled = hasControls;
            ResetFanSpeedButton.IsEnabled = hasControls;

            if (!hasControls)
            {
                FanControlValueText.Text = "--%";
                FanControlStatusText.Text =
                    "No controllable fan is exposed by this hardware. RPM is read-only; use firmware or the PC manufacturer's fan utility.";
            }
        }
        finally
        {
            isRefreshingFanControls = false;
        }

        if (supportedFanControls.Count > 0)
            UpdateSelectedFanControl();
    }

    private void FanControlComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (isRefreshingFanControls)
            return;

        UpdateSelectedFanControl();
    }

    private void UpdateSelectedFanControl()
    {
        if (FanControlComboBox.SelectedItem is not ComboBoxItem { Tag: FanControlEntry entry })
            return;

        FanControlSlider.Minimum = entry.Control.MinSoftwareValue;
        FanControlSlider.Maximum = entry.Control.MaxSoftwareValue;
        float currentValue = entry.Control.ControlMode == ControlMode.Software
            ? entry.Control.SoftwareValue
            : entry.Control.Sensor.Value ?? entry.Control.MinSoftwareValue;
        FanControlSlider.Value = Math.Clamp(
            (double)currentValue,
            FanControlSlider.Minimum,
            FanControlSlider.Maximum);
        FanControlSlider.IsEnabled = true;
        SetFanSpeedButton.IsEnabled = true;
        ResetFanSpeedButton.IsEnabled = true;
        FanControlStatusText.Text =
            entry.Control.ControlMode == ControlMode.Software
                ? "Manual control is active. Auto returns this fan to firmware control."
                : "This fan is using firmware control. Set Speed applies the selected percentage.";
        UpdateFanControlValueText();
    }

    private void FanControlSlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateFanControlValueText();
    }

    private void UpdateFanControlValueText()
    {
        if (FanControlValueText is not null && FanControlSlider is not null)
            FanControlValueText.Text = $"{FanControlSlider.Value:F0}%";
    }

    private void SetFanSpeedButton_Click(object sender, RoutedEventArgs e)
    {
        if (FanControlComboBox.SelectedItem is not ComboBoxItem { Tag: FanControlEntry entry })
            return;

        try
        {
            float value = (float)Math.Clamp(
                FanControlSlider.Value,
                entry.Control.MinSoftwareValue,
                entry.Control.MaxSoftwareValue);
            entry.Control.SetSoftware(value);
            if (entry.Control.ControlMode != ControlMode.Software)
            {
                throw new InvalidOperationException(
                    "The controller did not switch to software mode. The motherboard may reject manual fan control.");
            }

            softwareControlledFans[entry.Id] = entry;
            FanControlStatusText.Text =
                $"Set {entry.DisplayName} to {value:F0}% software control.";
        }
        catch (Exception ex) when (
            ex is InvalidOperationException or
            UnauthorizedAccessException or
            Win32Exception or
            ArgumentOutOfRangeException or
            NotSupportedException or
            IOException)
        {
            FanControlStatusText.Text =
                $"Could not set fan speed: {ex.Message}";
        }
    }

    private void ResetFanSpeedButton_Click(object sender, RoutedEventArgs e)
    {
        if (FanControlComboBox.SelectedItem is not ComboBoxItem { Tag: FanControlEntry entry })
            return;

        try
        {
            entry.Control.SetDefault();
            if (entry.Control.ControlMode == ControlMode.Software)
            {
                throw new InvalidOperationException(
                    "The controller remained in software mode.");
            }

            softwareControlledFans.Remove(entry.Id);
            FanControlStatusText.Text =
                $"{entry.DisplayName} returned to firmware automatic control.";
            UpdateSelectedFanControl();
        }
        catch (Exception ex) when (
            ex is InvalidOperationException or
            UnauthorizedAccessException or
            Win32Exception or
            ArgumentOutOfRangeException or
            NotSupportedException or
            IOException)
        {
            FanControlStatusText.Text =
                $"Could not restore automatic fan control: {ex.Message}";
        }
    }

    private void UpdateThermalMap(IEnumerable<IHardware> hardwareItems)
    {
        List<(string Hardware, string Sensor, float Temperature)> readings = new();
        foreach (IHardware hardware in hardwareItems)
        {
            foreach (ISensor sensor in hardware.Sensors)
            {
                if (sensor.SensorType != SensorType.Temperature ||
                    sensor.Value is not float temperature ||
                    !float.IsFinite(temperature) ||
                    temperature <= 0 ||
                    temperature > 150)
                    continue;

                readings.Add((hardware.Name, sensor.Name, temperature));
            }
        }

        ThermalMapPanel.Children.Clear();
        if (readings.Count == 0)
        {
            ThermalMapPanel.Children.Add(new TextBlock
            {
                Text = "No readable temperature sensors detected.",
                Foreground = Brushes.LightGray,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        Brush accentBrush =
            (Brush)FindResource("ThemeAccentBrush");
        foreach ((string hardware, string sensor, float temperature) in
                 readings.OrderByDescending(reading => reading.Temperature)
                     .Take(5))
        {
            StackPanel row = new()
            {
                Margin = new Thickness(0, 1, 0, 4)
            };
            Grid heading = new();
            heading.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
            heading.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = GridLength.Auto
            });
            TextBlock label = new()
            {
                Text = $"{hardware} | {sensor}",
                Foreground = Brushes.White,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            heading.Children.Add(label);
            TextBlock value = new()
            {
                Text = $"{temperature:F1}°C",
                Foreground = temperature >= 85
                    ? Brushes.OrangeRed
                    : temperature >= 70
                        ? Brushes.Orange
                        : accentBrush,
                FontSize = 11,
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid.SetColumn(value, 1);
            heading.Children.Add(value);
            row.Children.Add(heading);
            row.Children.Add(new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = Math.Clamp(temperature, 0, 100),
                Height = 7,
                Margin = new Thickness(0, 2, 0, 0),
                Background = new SolidColorBrush(Color.FromRgb(35, 40, 45)),
                Foreground = temperature >= 85
                    ? Brushes.OrangeRed
                    : temperature >= 70
                        ? Brushes.Orange
                        : accentBrush
            });
            ThermalMapPanel.Children.Add(row);
        }
    }

    private void UpdateClock()
    {
        DateTime now = DateTime.Now;
        DigitalClockText.Text = now.ToString("hh:mm:ss tt");

        double hourAngle = (now.Hour % 12) * 30 +
                           now.Minute * 0.5 +
                           now.Second / 120d;
        double minuteAngle = now.Minute * 6 + now.Second * 0.1;
        double secondAngle = now.Second * 6;

        HourHand.RenderTransform = new RotateTransform(hourAngle, 50, 50);
        MinuteHand.RenderTransform = new RotateTransform(minuteAngle, 50, 50);
        SecondHand.RenderTransform = new RotateTransform(secondAngle, 50, 50);
    }

    private static string FormatSensor(
        string label,
        ISensor? sensor,
        string unit,
        string format)
    {
        return sensor?.Value is float value
            ? $"{label}: {value.ToString(format)}{unit}"
            : $"{label}: N/A";
    }

    private static string ProfileStorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PCMonitoring",
        "layout-profiles.json");

    private void LoadProfileList()
    {
        try
        {
            if (File.Exists(ProfileStorePath))
            {
                string json = File.ReadAllText(ProfileStorePath);
                layoutProfiles =
                    JsonSerializer.Deserialize<List<LayoutProfile>>(json) ?? new();
            }

            RefreshProfileList();
            ProfileStatusText.Text = layoutProfiles.Count == 0
                ? "No saved profiles."
                : $"{layoutProfiles.Count} profile(s) available.";
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            JsonException)
        {
            ProfileStatusText.Text =
                $"Could not read saved profiles: {exception.Message}";
        }
    }

    private void RefreshProfileList(string? selectedName = null)
    {
        ProfilesComboBox.Items.Clear();
        foreach (LayoutProfile profile in layoutProfiles
                     .OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase))
        {
            ProfilesComboBox.Items.Add(profile.Name);
        }

        if (selectedName != null)
        {
            ProfilesComboBox.SelectedItem = layoutProfiles
                .FirstOrDefault(profile =>
                    string.Equals(
                        profile.Name,
                        selectedName,
                        StringComparison.OrdinalIgnoreCase))
                ?.Name;
        }
    }

    private static void WriteProfileList(IReadOnlyCollection<LayoutProfile> profiles)
    {
        string path = ProfileStorePath;
        string directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("The profile directory is unavailable.");
        Directory.CreateDirectory(directory);

        string temporaryPath = path + ".tmp";
        string json = JsonSerializer.Serialize(
            profiles,
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(temporaryPath, json);
        File.Move(temporaryPath, path, true);
    }

    private void ProfilesComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (ProfilesComboBox.SelectedItem is string name)
            ProfileNameTextBox.Text = name;
    }

    private void SaveProfileButton_Click(object sender, RoutedEventArgs e)
    {
        string name = ProfileNameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ProfileStatusText.Text = "Enter a profile name before saving.";
            return;
        }

        try
        {
            string password = RouterPasswordBox.Password;
            string? protectedPassword = string.IsNullOrEmpty(password)
                ? null
                : Convert.ToBase64String(ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(password),
                    ProfilePasswordEntropy,
                    DataProtectionScope.CurrentUser));

            LayoutProfile profile = new()
            {
                Name = name,
                Theme = (ThemeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString()
                    ?? "Cyan",
                CardSizePercent = CardSizeSlider.Value,
                CardPositions = GetDashboardCards().ToDictionary(
                    card => card.Name,
                    card => new CardPosition
                    {
                        Left = Canvas.GetLeft(card.Card),
                        Top = Canvas.GetTop(card.Card)
                    },
                    StringComparer.Ordinal),
                RouterAddress = RouterAddressTextBox.Text,
                RouterUsername = RouterUsernameTextBox.Text,
                ProtectedRouterPassword = protectedPassword
            };

            List<LayoutProfile> updatedProfiles = layoutProfiles
                .Where(existing => !string.Equals(
                    existing.Name,
                    name,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
            updatedProfiles.Add(profile);
            WriteProfileList(updatedProfiles);
            layoutProfiles = updatedProfiles;
            RefreshProfileList(name);
            ProfileStatusText.Text = $"Saved profile “{name}”.";
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            CryptographicException or
            ArgumentException)
        {
            ProfileStatusText.Text =
                $"Could not save profile: {exception.Message}";
        }
    }

    private void LoadProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesComboBox.SelectedItem is not string name)
        {
            ProfileStatusText.Text = "Select a profile to load.";
            return;
        }

        LayoutProfile? profile = layoutProfiles.FirstOrDefault(existing =>
            string.Equals(
                existing.Name,
                name,
                StringComparison.OrdinalIgnoreCase));
        if (profile == null)
        {
            ProfileStatusText.Text = "The selected profile could not be found.";
            return;
        }

        try
        {
            if (profile.CardSizePercent < CardSizeSlider.Minimum ||
                profile.CardSizePercent > CardSizeSlider.Maximum ||
                !double.IsFinite(profile.CardSizePercent))
            {
                throw new InvalidDataException(
                    "The profile contains an invalid card size.");
            }

            string password = string.IsNullOrEmpty(profile.ProtectedRouterPassword)
                ? string.Empty
                : Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(profile.ProtectedRouterPassword),
                    ProfilePasswordEntropy,
                    DataProtectionScope.CurrentUser));

            ComboBoxItem? themeItem = ThemeCombo.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item =>
                    string.Equals(
                        item.Content?.ToString(),
                        profile.Theme,
                        StringComparison.OrdinalIgnoreCase));
            if (themeItem == null)
                throw new InvalidDataException("The profile contains an unknown theme.");

            ThemeCombo.SelectedItem = themeItem;
            CardSizeSlider.Value = profile.CardSizePercent;
            ApplyCardPositions(profile.CardPositions);
            RouterAddressTextBox.Text = profile.RouterAddress;
            RouterUsernameTextBox.Text = profile.RouterUsername;
            RouterPasswordBox.Password = password;
            ProfileStatusText.Text = $"Loaded profile “{profile.Name}”.";
        }
        catch (Exception exception) when (
            exception is CryptographicException or
            FormatException or
            InvalidDataException or
            ArgumentException)
        {
            ProfileStatusText.Text =
                $"Could not load profile: {exception.Message}";
        }
    }

    private void DeleteProfileButton_Click(object sender, RoutedEventArgs e)
    {
        string name = ProfilesComboBox.SelectedItem as string
            ?? ProfileNameTextBox.Text.Trim();
        LayoutProfile? profile = layoutProfiles.FirstOrDefault(existing =>
            string.Equals(
                existing.Name,
                name,
                StringComparison.OrdinalIgnoreCase));
        if (profile == null)
        {
            ProfileStatusText.Text = "Select a saved profile to delete.";
            return;
        }

        if (MessageBox.Show(
                $"Delete the profile “{profile.Name}”?",
                "Delete layout profile",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            List<LayoutProfile> updatedProfiles = layoutProfiles
                .Where(existing => !ReferenceEquals(existing, profile))
                .ToList();
            WriteProfileList(updatedProfiles);
            layoutProfiles = updatedProfiles;
            ProfileNameTextBox.Clear();
            RefreshProfileList();
            ProfileStatusText.Text = $"Deleted profile “{profile.Name}”.";
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException)
        {
            ProfileStatusText.Text =
                $"Could not delete profile: {exception.Message}";
        }
    }

    private IEnumerable<(string Name, Border Card)> GetDashboardCards()
    {
        yield return (nameof(CpuCard), CpuCard);
        yield return (nameof(GpuCard), GpuCard);
        yield return (nameof(RamCard), RamCard);
        yield return (nameof(SystemCard), SystemCard);
        yield return (nameof(NetworkCard), NetworkCard);
        yield return (nameof(WifiDevicesCard), WifiDevicesCard);
        yield return (nameof(FanCard), FanCard);
        yield return (nameof(WarningCard), WarningCard);
        yield return (nameof(SecurityCard), SecurityCard);
        yield return (nameof(ThreatScanCard), ThreatScanCard);
        yield return (nameof(WebcamCard), WebcamCard);
        yield return (nameof(ThermalMapCard), ThermalMapCard);
        yield return (nameof(SignalTraceCard), SignalTraceCard);
        yield return (nameof(NetwatchCard), NetwatchCard);
        yield return (nameof(SystemIntegrityCard), SystemIntegrityCard);
        yield return (nameof(TaskManagerCard), TaskManagerCard);
    }

    private void ApplyCardPositions(
        IReadOnlyDictionary<string, CardPosition>? positions)
    {
        if (positions == null)
            return;

        List<(Border Card, double Left, double Top)> placements = new();
        foreach ((string name, Border card) in GetDashboardCards())
        {
            if (!positions.TryGetValue(name, out CardPosition? position))
                continue;

            if (position == null ||
                !double.IsFinite(position.Left) ||
                !double.IsFinite(position.Top))
            {
                throw new InvalidDataException(
                    $"The profile contains an invalid position for {name}.");
            }

            double maxLeft = Math.Max(
                0,
                DashboardCanvas.Width - card.Width -
                card.Margin.Left - card.Margin.Right);
            double maxTop = Math.Max(
                0,
                DashboardCanvas.Height - card.Height -
                card.Margin.Top - card.Margin.Bottom);
            placements.Add((
                card,
                Math.Clamp(position.Left, 0, maxLeft),
                Math.Clamp(position.Top, 0, maxTop)));
        }

        foreach ((Border card, double left, double top) in placements)
        {
            Canvas.SetLeft(card, left);
            Canvas.SetTop(card, top);
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsPanel.Visibility =
            SettingsPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void CloseSettings_Click(object sender, RoutedEventArgs e)
    {
        SettingsPanel.Visibility = Visibility.Collapsed;
    }

    private async void RefreshWifiDevicesButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await RefreshWifiDevicesAsync(false);
    }

    private void ThemeCombo_Changed(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (ThemeCombo.SelectedItem is ComboBoxItem item)
        {
            Color accentColor;
            Color cardBackgroundColor;
            Color headerColor;
            switch (item.Content?.ToString())
            {
                case "Magenta":
                    Background = new SolidColorBrush(
                        Color.FromRgb(30, 0, 30));
                    accentColor = Color.FromRgb(255, 0, 255);
                    cardBackgroundColor = Color.FromRgb(27, 16, 27);
                    headerColor = Color.FromRgb(127, 255, 212);
                    break;

                case "Green":
                    Background = new SolidColorBrush(
                        Color.FromRgb(0, 30, 0));
                    accentColor = Color.FromRgb(0, 255, 0);
                    cardBackgroundColor = Color.FromRgb(16, 27, 16);
                    headerColor = Color.FromRgb(255, 102, 204);
                    break;

                default:
                    Background = new SolidColorBrush(
                        Color.FromRgb(9, 9, 11));
                    accentColor = Color.FromRgb(0, 255, 255);
                    cardBackgroundColor = Color.FromRgb(16, 25, 27);
                    headerColor = Color.FromRgb(255, 179, 71);
                    break;
            }

            Resources["ThemeAccentBrush"] =
                new SolidColorBrush(accentColor);
            Resources["ThemeAccentColor"] = accentColor;
            Resources["ThemeCardBackgroundBrush"] =
                new SolidColorBrush(cardBackgroundColor);
            Resources["ThemeHeaderBrush"] =
                new SolidColorBrush(headerColor);

            if (warningThemeActive)
            {
                warningOriginalBackground = Background;
                warningOriginalAccentBrush = Resources["ThemeAccentBrush"];
                warningOriginalAccentColor = Resources["ThemeAccentColor"];
                warningOriginalCardBackgroundBrush =
                    Resources["ThemeCardBackgroundBrush"];
                warningOriginalHeaderBrush = Resources["ThemeHeaderBrush"];
                ApplyWarningTheme();
            }
        }
    }

    private void RefreshCombo_Changed(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (RefreshCombo.SelectedItem is ComboBoxItem item)
        {
            switch (item.Content?.ToString())
            {
                case "250 ms":
                    timer.Interval = TimeSpan.FromMilliseconds(250);
                    break;

                case "500 ms":
                    timer.Interval = TimeSpan.FromMilliseconds(500);
                    break;

                case "1000 ms":
                    timer.Interval = TimeSpan.FromSeconds(1);
                    break;

                case "2000 ms":
                    timer.Interval = TimeSpan.FromSeconds(2);
                    break;
            }
        }
    }

    private void CardSizeSlider_Changed(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (CpuCard == null || GpuCard == null ||
            RamCard == null || SystemCard == null || NetworkCard == null ||
            WifiDevicesCard == null || FanCard == null || WarningCard == null ||
            SecurityCard == null || ThreatScanCard == null ||
            WebcamCard == null || ThermalMapCard == null ||
            SignalTraceCard == null || NetwatchCard == null ||
            SystemIntegrityCard == null || TaskManagerCard == null ||
            CardSizeValue == null ||
            StorageBarsScrollViewer == null || WifiDevicesScrollViewer == null ||
            FanSpeedsScrollViewer == null || WarningsScrollViewer == null ||
            SecurityStatusScrollViewer == null ||
            ThermalMapScrollViewer == null ||
            NetwatchConnectionsScrollViewer == null ||
            SystemIntegrityScrollViewer == null ||
            TaskManagerListScrollViewer == null ||
            TaskManagerHistoryScrollViewer == null ||
            NetworkSpeedGraphCanvas == null)
            return;

        double scale = e.NewValue / 100;
        foreach (Border card in new[]
                 {
                     CpuCard, GpuCard, RamCard, SystemCard, NetworkCard,
                     WifiDevicesCard, FanCard, WarningCard, SecurityCard,
                     ThreatScanCard, WebcamCard, ThermalMapCard,
                     SignalTraceCard, NetwatchCard, SystemIntegrityCard,
                     TaskManagerCard
                 })
        {
            card.Width = 440 * scale;
            card.Height = (card == WebcamCard
                ? 400
                : card == NetwatchCard
                    ? 280
                    : card == FanCard
                        ? 300
                    : card == TaskManagerCard
                        ? 300
                        : 230) * scale;
        }

        StorageBarsScrollViewer.MaxHeight =
            Math.Max(30, SystemCard.Height - 145);
        WifiDevicesScrollViewer.MaxHeight =
            Math.Max(20, WifiDevicesCard.Height - 155);
        FanSpeedsScrollViewer.MaxHeight =
            Math.Max(30, FanCard.Height - 175);
        WarningsScrollViewer.MaxHeight =
            Math.Max(20, WarningCard.Height - 75);
        SecurityStatusScrollViewer.MaxHeight =
            Math.Max(20, SecurityCard.Height - 75);
        ThermalMapScrollViewer.MaxHeight =
            Math.Max(20, ThermalMapCard.Height - 75);
        NetwatchConnectionsScrollViewer.MaxHeight =
            Math.Max(20, NetwatchCard.Height - 160);
        SystemIntegrityScrollViewer.MaxHeight =
            Math.Max(20, SystemIntegrityCard.Height - 75);
        TaskManagerListScrollViewer.MaxHeight =
            Math.Max(20, TaskManagerCard.Height - 80);
        TaskManagerHistoryScrollViewer.MaxHeight =
            Math.Max(20, TaskManagerCard.Height - 80);
        NetworkSpeedGraphCanvas.Height = 48 * scale;
        CardSizeValue.Text = $"{e.NewValue:0}%";
    }

    private void CardVisibilityChanged(
        object sender,
        RoutedEventArgs e)
    {
        UpdateCardVisibility();
    }

    private void UpdateCardVisibility()
    {
        if (CpuCard != null && ShowCpuCheck != null)
            CpuCard.Visibility = ShowCpuCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (GpuCard != null && ShowGpuCheck != null)
            GpuCard.Visibility = ShowGpuCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (RamCard != null && ShowRamCheck != null)
            RamCard.Visibility = ShowRamCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (SystemCard != null && ShowSystemCheck != null)
            SystemCard.Visibility = ShowSystemCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (NetworkCard != null && ShowNetworkCheck != null)
            NetworkCard.Visibility = ShowNetworkCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (WifiDevicesCard != null && ShowWifiDevicesCheck != null)
            WifiDevicesCard.Visibility = ShowWifiDevicesCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (FanCard != null && ShowFanCheck != null)
            FanCard.Visibility = ShowFanCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (SecurityCard != null && ShowSecurityCheck != null)
            SecurityCard.Visibility = ShowSecurityCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (ThreatScanCard != null && ShowThreatScanCheck != null)
            ThreatScanCard.Visibility = ShowThreatScanCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (WebcamCard != null && ShowWebcamCheck != null)
            WebcamCard.Visibility = ShowWebcamCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (ThermalMapCard != null && ShowThermalMapCheck != null)
            ThermalMapCard.Visibility = ShowThermalMapCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (SignalTraceCard != null && ShowSignalTraceCheck != null)
            SignalTraceCard.Visibility = ShowSignalTraceCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (NetwatchCard != null && ShowNetwatchCheck != null)
            NetwatchCard.Visibility = ShowNetwatchCheck.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (SystemIntegrityCard != null && ShowSystemIntegrityCheck != null)
            SystemIntegrityCard.Visibility =
                ShowSystemIntegrityCheck.IsChecked == true
                    ? Visibility.Visible
                    : Visibility.Collapsed;

        if (TaskManagerCard != null && ShowTaskManagerCheck != null)
            TaskManagerCard.Visibility =
                ShowTaskManagerCheck.IsChecked == true
                    ? Visibility.Visible
                    : Visibility.Collapsed;
    }

    private void AttachCardDragging(Border card)
    {
        if (card.Child is not UIElement cardContent)
            return;

        Grid cardLayout = new();
        card.Child = null;
        cardLayout.Children.Add(cardContent);

        foreach ((HorizontalAlignment horizontal, VerticalAlignment vertical) in
                 new[]
                 {
                     (HorizontalAlignment.Left, VerticalAlignment.Top),
                     (HorizontalAlignment.Right, VerticalAlignment.Top),
                     (HorizontalAlignment.Left, VerticalAlignment.Bottom),
                     (HorizontalAlignment.Right, VerticalAlignment.Bottom)
                 })
        {
            Border handle = new()
            {
                Width = 22,
                Height = 22,
                HorizontalAlignment = horizontal,
                VerticalAlignment = vertical,
                Background = new SolidColorBrush(Color.FromArgb(220, 12, 20, 24)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.SizeAll,
                Tag = card,
                ToolTip = "Drag this corner to move the box",
                Child = CreateCardDragGlyph()
            };
            handle.SetResourceReference(
                Border.BorderBrushProperty,
                "ThemeAccentBrush");
            handle.PreviewMouseLeftButtonDown += CardDragStarted;
            cardLayout.Children.Add(handle);
        }

        card.Child = cardLayout;
        card.Cursor = Cursors.Arrow;
        card.PreviewMouseMove += CardDragMoved;
        card.PreviewMouseLeftButtonUp += CardDragEnded;
    }

    private TextBlock CreateCardDragGlyph()
    {
        TextBlock glyph = new()
        {
            Text = "⋱",
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        glyph.SetResourceReference(
            TextBlock.ForegroundProperty,
            "ThemeAccentBrush");
        return glyph;
    }

    private void CardDragStarted(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border handle ||
            handle.Tag is not Border card)
            return;

        draggedCard = card;
        dragStart = e.GetPosition(DashboardCanvas);
        cardStartPosition = new Point(
            Canvas.GetLeft(draggedCard),
            Canvas.GetTop(draggedCard));
        isDragging = false;
        draggedCard.CaptureMouse();
        e.Handled = true;
    }

    private void CardDragMoved(object sender, MouseEventArgs e)
    {
        if (draggedCard == null || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point position = e.GetPosition(DashboardCanvas);
        double deltaX = position.X - dragStart.X;
        double deltaY = position.Y - dragStart.Y;

        if (!isDragging &&
            Math.Abs(deltaX) < 8 &&
            Math.Abs(deltaY) < 8)
            return;

        isDragging = true;

        double maxLeft = DashboardCanvas.Width -
            draggedCard.Width -
            draggedCard.Margin.Left -
            draggedCard.Margin.Right;
        double maxTop = DashboardCanvas.Height -
            draggedCard.Height -
            draggedCard.Margin.Top -
            draggedCard.Margin.Bottom;

        Canvas.SetLeft(
            draggedCard,
            Math.Clamp(cardStartPosition.X + deltaX, 0, maxLeft));
        Canvas.SetTop(
            draggedCard,
            Math.Clamp(cardStartPosition.Y + deltaY, 0, maxTop));
    }

    private void CardDragEnded(object sender, MouseButtonEventArgs e)
    {
        draggedCard?.ReleaseMouseCapture();

        draggedCard = null;
        isDragging = false;
    }

    private void DashboardScrollViewer_Loaded(object sender, RoutedEventArgs e)
    {
        DashboardScrollViewer.ScrollToHorizontalOffset(
            50460 - DashboardScrollViewer.ViewportWidth / 2);
        DashboardScrollViewer.ScrollToVerticalOffset(
            50250 - DashboardScrollViewer.ViewportHeight / 2);
    }
}