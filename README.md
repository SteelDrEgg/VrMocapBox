# VrMocapBox

English | [简体中文](README.zh-CN.md)

VrMocapBox (VMB) routes motion-capture data between VR tools. It takes body
poses, trackers and face tracking from VMC senders, SteamVR devices and face
tracking apps, lets you pick which entries (a bone, a tracker, an expression)
go where, and sends them on to VMC receivers, face tracking receivers, other
VrMocapBox instances, or to SteamVR as virtual trackers.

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

## Documentation

The documentation is in Chinese.

- [Usage](docs/usage.md): getting started and common setups
- [Warudo integration](docs/warudo.md) covers standalone avatar export, optional Native and VRCFT profiles, and input calibration.
- [Reference](docs/reference.md): UI, command line, profile format, firewall
- [Design](docs/design.md)
- [VMB protocol](docs/vmb-protocol.md)
- [Development guide](docs/development.md): build, module map, layering, conventions
- [Roadmap](docs/roadmap.md)

Each project under `src/` has its own `README.md`.

## License

[Apache License 2.0](LICENSE).
