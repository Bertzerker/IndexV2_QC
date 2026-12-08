# IndexV2_QC

Windows asset browser for Quake Champions, based on the [StremaLot fork](https://github.com/StremaLot/IndexV2_QC) of [IndexV2](https://github.com/Wildenhaus/IndexV2).

The original multi-title solution also contains profiles for Halo: Combat Evolved Anniversary, Halo 2 Anniversary and Space Marine 2. The Windows build below packages the Quake Champions profile.

![Awoken in the original IndexV2_QC viewer](Awoken.jpg)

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
- Under **Model → Characters** or **Model → Weapons**, double-click a template. For example, `cc_ranger.tpl` uses vertex data from a companion file, while `wpn_shotgun_01_00.tpl` includes its geometry. Characters with a complete standard outfit open with its head, torso and legs visible. Use the mesh list to toggle individual parts and accessories.

## Export a Quake 3 or Quake 4 map

1. Open a level, then choose **File → Export** in its mesh tab.
2. Select **Quake 3 (.map)** or **Quake 4 (.map)** and an output directory. Enable **Remove LODs** and **Remove Volumes** to exclude alternate detail levels and helper geometry.
3. Set the unit scale and patch limit. The default limit of 12,000 keeps large arenas manageable in an editor. The reducer groups nearby vertices and keeps UVs and material names on the remaining faces. Small features and narrow gaps can change. Select full detail to retain every valid triangle after filtering.
4. To include diffuse textures, enable **Export Textures** and choose your game or mod content directory as the output directory. The map goes in `maps/<level>_q3.map` or `maps/<level>_q4.map`. Loaded diffuse images go in `textures/qc/*.tga`, with matching Quake 4 material definitions in `materials/qc_*.mtr`. Existing shared textures and definitions are reused unless **Overwrite Existing** is enabled. The log lists materials whose diffuse image could not be found.
5. With **Export Textures** disabled, the single `.map` goes directly in the selected directory. Open the map in an editor for the target game. It contains patch surfaces, six enclosing caulk brushes and a provisional player start. Check the spawn and collision, add pickups and triggers, and review material effects before using it for a match.

## Check the preview against installed game data

After building, pass the game folder and one or more exact archive entry names to the preview test. It loads the selected assets through the profile and checks their WPF scene bounds and visible meshes.

```powershell
dotnet run -c Release --project tools/PreviewSmoke -- 'E:\SteamLibrary\steamapps\common\quakechampions' '[scene]\awoken.lg' '[tpl]\cc_ranger.tpl' '[tpl]\wpn_shotgun_01_00.tpl'
```
