# IndexV2_QC

Windows asset browser for Quake Champions, based on the [StremaLot fork](https://github.com/StremaLot/IndexV2_QC) of [IndexV2](https://github.com/Wildenhaus/IndexV2).

## Build and open Quake Champions

On x64 Windows, install Git and the .NET 8 SDK or a newer .NET SDK. The published app uses the .NET 8 Desktop Runtime (x64). From the repository directory, run the following in PowerShell.

```powershell
.\tools\Build-QC.ps1
.\artifacts\IndexV2_QC-win-x64\Index.App.exe
```

The build pins and patches LibSaber and installs the Quake Champions profile next to the executable. Use the **+** button to select your `steamapps\common\quakechampions` folder, select the detected profile, then choose **Launch**. The app reads the PAK indexes directly from the game files.

## Sounds, maps and models

- Open **Sounds** in the asset browser and double-click a bank. The text view lists its sample names and supports **Ctrl+F**. **File → Export** writes the original FMOD bank. Desktop and surround banks have separate entries.
- Open a `.lg` asset under **Map (Work in Progress)** for the textured 3D preview. The viewer hides recognized secondary LODs and volume meshes on initial load.
- Under **Model → Characters** or **Model → Weapons**, double-click a template. For example, `cc_ranger.tpl` uses vertex data from a companion file, while `wpn_shotgun_01_00.tpl` includes its geometry. A character template can contain multiple outfits or body parts. Individual meshes can be toggled in the preview.

## Export a Quake 3 or Quake 4 map

1. Open a level, then choose **File → Export** in its mesh tab.
2. Select **Quake 3 (.map)** or **Quake 4 (.map)** and an output directory. Enable **Remove LODs** and **Remove Volumes** to exclude alternate detail levels and helper geometry.
3. Set the unit scale and patch limit. The default limit of 12,000 keeps large arenas manageable in an editor. The reducer groups nearby vertices and keeps UVs and material names on the remaining faces. Small features and narrow gaps can change. Select full detail to retain every valid triangle after filtering.
4. Open `<level>_q3.map` or `<level>_q4.map` in an editor for the selected game. The files contain patch surfaces, six enclosing caulk brushes and a provisional player start. Assign materials to the generated `textures/qc/` names, check the spawn and collision, and add gameplay entities before using the map for a match.

The map sources use editable world geometry and reference material names. Game textures, original QC spawns, pickups and triggers are outside the map export.

## Check the preview against installed game data

After building, pass the game folder and one or more exact archive entry names to the preview test. It loads the selected assets through the profile and checks their WPF scene bounds and visible meshes.

```powershell
dotnet run -c Release --project tools/PreviewSmoke -- 'E:\SteamLibrary\steamapps\common\quakechampions' '[scene]\awoken.lg' '[tpl]\cc_ranger.tpl' '[tpl]\wpn_shotgun_01_00.tpl'
```
