# Pulse

A polished Windows task manager built with WPF / .NET 10.

- **Processes** – CPU, memory, disk and GPU per process (with per-GPU filter), grouping, search, end task
- **Performance** – live graphs for CPU (overall / per core), memory, disks, network adapters and every GPU; hover a graph to see the top apps at that second
- **Power** – live wattage (CPU package via RAPL, NVIDIA GPU via NVML, battery charge/discharge rate), session energy use
- **Usage history** – per-minute history (1 hour – 30 days) of CPU, memory, disk, network, GPU and power stored in SQLite; hover or pin any point to see which apps were running
- **App history** – CPU time, GPU time, disk I/O, peak memory and running time per app
- Tray icon with live CPU graph, start with Windows, close to tray

## Build

```
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained false -p:DebugType=none -o publish
```

Requires the .NET 10 Desktop Runtime. Data is stored in `%LOCALAPPDATA%\Pulse`.

## License

Source-available under the [PolyForm Noncommercial License 1.0.0](LICENSE.md): you're free to use, study, modify and share Pulse for any **noncommercial** purpose. Selling it or using it commercially requires written permission from the author — open an issue or contact [@bigouncereal2-jpg](https://github.com/bigouncereal2-jpg).
