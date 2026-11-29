# Pulse (WPF task manager)

- Build: `dotnet build -c Debug` (output `bin/Debug/net10.0-windows/Pulse.exe`)
- Release: `dotnet publish -c Release -r win-x64 --self-contained false -p:DebugType=none -o publish`
  (avoid PublishSingleFile; it balloons to ~150 MB)
- Dev args: `--page=processes|performance|history|apphistory|settings`, `--device=cpu|mem|disk:|net:|gpu:`, `--tray`
- Data/logs: `%LOCALAPPDATA%\Pulse` (settings.json, history.db, error.log)
- Single-instance: kill a running Pulse.exe before rebuilding.
