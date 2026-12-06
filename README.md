# VrMocapBox

English | [简体中文](README.zh-CN.md)

VrMocapBox (VMB) routes motion-capture data between VR tools. It takes poses
from VMC senders and SteamVR devices, lets you pick which channels go where,
and sends them on to VMC receivers or to SteamVR as virtual trackers.

![VrMocapBox](docs/screenshots/08-en-US.png)

## Features

- Sources: VMC over OSC, SteamVR (OpenVR) devices
- Outputs: VMC over OSC, SteamVR virtual trackers (bundled VMB driver)
- Per-channel routing between any sources and outputs
- Graphical app and a command-line tool (`vrmocapbox-cli`)
- English and Simplified Chinese UI

## Requirements

- Windows 10 or later, x64
- To build: .NET 10 SDK

## Build

```powershell
./build.ps1          # self-contained builds in artifacts/win-x64
dotnet run --project src/VrMocapBox.App
```

## Documentation

The documentation is currently in Chinese.

- [Usage](docs/usage.md)
- [Design](docs/design.md)
- [OSC extensions](docs/osc-api.md)
- [Development guide](docs/development.md)

## License

[Apache License 2.0](LICENSE).