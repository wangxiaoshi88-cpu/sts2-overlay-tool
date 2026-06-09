# STS2 Overlay Tool
<img width="1922" height="1127" alt="8f012150154c92dd96624b6526066fe9" src="https://github.com/user-attachments/assets/9408055d-d9d5-4e5b-af56-9fb3ff2e719a" />

STS2 Overlay Tool is an unofficial Slay the Spire 2 combat telemetry overlay.
It has two parts:

- `Sts2OverlayExporter`: a lightweight STS2 mod that exports read-only combat data to JSON.
- `OverlayApp`: a transparent Windows overlay that reads that JSON and displays combat metrics.

Current features include total damage, damage taken, cards played, turn number,
best in-budget damage/block plans, and multiplayer damage share bars.

## Status

This project targets early Slay the Spire 2 builds and may break when the game
updates internal APIs. It is not affiliated with Mega Crit or Slay the Spire 2.

## Install From A Release

1. Download the latest `Sts2OverlayTool-*-win-x64.zip` from GitHub Releases.
2. Extract the zip somewhere permanent.
3. Copy these files into your Slay the Spire 2 `mods` folder:
   - `Sts2OverlayExporter.dll`
   - `Sts2OverlayExporter.json`
4. Start Slay the Spire 2.
5. Run `OverlayApp.exe`.

The exporter writes runtime data to:

```text
%APPDATA%\SlayTheSpire2\overlay\state.json
```

The overlay reads that file and automatically positions itself over the game
window. Use the gear button to move the overlay or adjust opacity/scale.

## Build From Source

Requirements:

- Windows
- .NET 9 SDK
- A local Slay the Spire 2 install

Build the overlay app:

```powershell
dotnet build src\OverlayApp\OverlayApp.csproj -c Release
```

Build the exporter mod by passing your game install directory:

```powershell
dotnet build src\Sts2OverlayExporter\Sts2OverlayExporter.csproj -c Release -p:Sts2GameDir="C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2"
```

If your game is installed elsewhere, replace `Sts2GameDir` with that folder.
The project expects game assemblies under:

```text
<Sts2GameDir>\data_sts2_windows_x86_64
```

## Publish A Local Package

Example Windows x64 publish:

```powershell
dotnet publish src\OverlayApp\OverlayApp.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishReadyToRun=false -o dist\Sts2OverlayTool
dotnet build src\Sts2OverlayExporter\Sts2OverlayExporter.csproj -c Release -p:Sts2GameDir="C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2"
Copy-Item src\Sts2OverlayExporter\bin\Release\net9.0\Sts2OverlayExporter.dll dist\Sts2OverlayTool\
Copy-Item packaging\Sts2OverlayExporter.json dist\Sts2OverlayTool\
Compress-Archive -Path dist\Sts2OverlayTool\* -DestinationPath dist\Sts2OverlayTool-v0.1.3-win-x64.zip -Force
```

Do not commit `dist/` output to git. Upload release zips to GitHub Releases.

## Development Notes

- `tools/Inspector` is a small reflection helper for inspecting STS2 game types.
- `packaging/Sts2OverlayExporter.json` is the mod manifest copied into release packages.
- The exporter intentionally marks `affects_gameplay` as `false` and only writes overlay telemetry.

## License

MIT License. See `LICENSE`.
