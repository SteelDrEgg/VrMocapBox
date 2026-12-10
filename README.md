# VrMocapBox

English | [简体中文](README.zh-CN.md)

VrMocapBox (VMB) routes motion-capture data between VR tools. It takes poses
from VMC senders and SteamVR devices, lets you pick which entries (a bone, a
tracker) go where, and sends them on to VMC receivers, to other VrMocapBox
instances, or to SteamVR as virtual trackers.

![VrMocapBox](docs/screenshots/08-en-US.png)

## Features

- Data is typed: trackers, humanoid poses, face tracking (iFacialMocap input and output, PaperTracker and VRCFT inputs so far); a route only connects inputs and outputs of the same type
- Inputs: VMC (raw, tracker, pose), VMB (tracker, pose, face), SteamVR (OpenVR) devices
- Outputs: VMC (raw, tracker, pose), VMB (tracker, pose, face), SteamVR virtual trackers (bundled VMB driver)
- Per-entry routing, e.g. pass a VMC stream through and replace a few bones from another input
- Shared receivers and transmitters for VMC and VMB: several inputs share one port, several outputs share one target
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

## Modules

| Project | Role |
|---|---|
| `VrMocapBox.Core` | Data types and frames, routing table, engine, profiles |
| `VrMocapBox.Osc` | OSC encoding/decoding, UDP |
| `VrMocapBox.OscTransport` | Generic OSC receiver/transmitter shared by VMC and VMB |
| `VrMocapBox.Adapters.Vmc` | VMC inputs and outputs (official protocol only) |
| `VrMocapBox.Adapters.Vmb` | VMB protocol inputs and outputs (VrMocapBox to VrMocapBox) |
| `VrMocapBox.Adapters.SteamVR` | SteamVR (OpenVR) input |
| `VrMocapBox.Adapters.IFacialMocap` | iFacialMocap face tracking input and output |
| `VrMocapBox.Adapters.PaperTracker` | PaperTracker face tracking input (its OSC output extension) |
| `VrMocapBox.Adapters.VrChat` | VRCFT face tracking input (VRChat native face tracking format) |
| `VrMocapBox.Adapters.Vmt` | SteamVR virtual tracker output, driver installation |
| `VrMocapBox.Runtime` | UI-independent application logic |
| `VrMocapBox.App` / `VrMocapBox.Cli` | Graphical app / command line |

Each project has its own `README.md`; see the [development guide](docs/development.md).

## Documentation

The documentation is currently in Chinese.

- [Usage](docs/usage.md)
- [Design](docs/design.md)
- [OSC and protocol reference](docs/osc-api.md)
- [Development guide](docs/development.md)

## License

[Apache License 2.0](LICENSE).