# PC Monitoring

A Windows desktop dashboard for monitoring PC hardware, network activity, and
Windows security status.

## Features

- CPU, GPU, memory, storage, temperature, and fan monitoring where supported by
  the detected hardware.
- Wi-Fi and Ethernet link statistics and live download/upload graphs.
- Local network device and connection views, plus inbound IPv4 ping alerts.
- Optional NETGEAR Nighthawk router client lists, including RAX50/RAX50v2
  firmware that supports the attached-device SOAP API. The scanner tries the
  router's HTTP/HTTPS SOAP endpoint and falls back to the legacy client-list
  response when needed.
- Windows Security status and Microsoft Defender scan controls.
- On-demand webcam preview inside the dashboard. The app does not record or
  save webcam video.
- Publishes CPU/GPU temperatures and Wi-Fi/Ethernet traffic rates for the local
  voice assistant at `%LOCALAPPDATA%\PCMonitoring\assistant-telemetry.json`.
  The snapshot does not contain connection endpoints, process lists, or
  credentials.
- Resizable, movable dashboard panels with a cyberpunk-inspired theme.

Hardware readings depend on device and driver support. The network graph samples
one selected Wi-Fi adapter and one selected Ethernet adapter.

## Requirements

- Windows x64.
- Administrator approval at startup. The application manifest requests
  elevation for hardware access and network monitoring.
- A webcam and Windows camera privacy permission to use the webcam preview.

The Netwatch ping alert observes IPv4 echo requests that reach this PC. Routers
and firewalls may block or route probes before they arrive, and a ping by itself
does not indicate a compromise. Signal Trace Wi-Fi details also depend on
Windows WLAN AutoConfig being available.

## Build and publish

Install the .NET 10 SDK, then run these commands from the project directory:

```powershell
dotnet restore .\PCMonitoring.csproj
dotnet build .\PCMonitoring.csproj -c Release
dotnet publish .\PCMonitoring.csproj -c Release -p:PublishProfile=win-x64-folder
```

The publish profile creates a self-contained Windows x64 folder deployment under
`bin\Release\net10.0-windows\win-x64\publish`. Distribute the complete publish
folder (or a ZIP of it), not only `PCMonitoring.exe`; native OpenCV runtime files
are included alongside the application.

The profile is intended for direct-download testing, not Microsoft Store
submission. Test the published folder on a clean Windows x64 PC and sign the
release binaries before public distribution.
