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

The build publishes the app and its local MCP server together. It pins and patches LibSaber and extracts an x64 FFmpeg binary from the checksum-verified Windows wheel of [imageio-ffmpeg 0.6.0](https://pypi.org/project/imageio-ffmpeg/0.6.0/). You can supply an existing standalone Windows FFmpeg build with the `libmp3lame` and `libvorbis` encoders using `-FfmpegPath C:\Tools\ffmpeg.exe`. The app uses FMOD from the selected game installation to decode audio.

Use the **+** button to select your `steamapps\common\quakechampions` folder, select the detected profile, then choose **Launch**. The app reads the PAK indexes directly from the game files.

## Sounds, maps and models

- Under **Sounds**, double-click a bank to list its samples. **File → Export** can save the original FMOD bank or decode its samples to WAV, Ogg Vorbis or MP3. Desktop and surround banks have separate entries.
- Open a `.lg` asset under **Map (Work in Progress)** for the textured 3D preview. The viewer hides recognized secondary LODs and volume meshes on initial load.
- Under **Model → Characters** or **Model → Weapons**, double-click a template. For example, `cc_ranger.tpl` uses vertex data from a companion file, while `wpn_shotgun_01_00.tpl` includes its geometry. Characters with a complete standard outfit open with its head, torso and legs visible. Use the mesh list to toggle individual parts and accessories.

## Extract audio

Open the bank and choose **File → Export**. Set the audio format and select **Entire bank** or a numbered sample. Each exported clip gets its sample number and name. WAV stores decoded PCM. Ogg uses Vorbis and MP3 uses LAME. To copy the original file, select **Bank**. For audio encoding you can also set `QC_FFMPEG` to the full path of a compatible FFmpeg executable.

## Export a model as IQM

Open a character or weapon template and show the parts you want in the **Meshes** list. Filter the **Animation** list below the viewport, select a clip, and use **Play** or drag the timeline to inspect a pose. Try `RANGER_JUMP_FORWARD` on `cc_ranger.tpl`, `shoot` on `wpn_shotgun_01_00.tpl`, or first-person shotgun motion on `cc_hands_ranger.tpl`.

Choose **File → Export → IQM v2 (.iqm)** to write the selected clip, visible surfaces, UVs, normals, materials and skeleton in one file. **Bind pose** clears the clip for a static mesh export. **Export Textures** writes available diffuse images under `textures/qc`. The viewer reads plain and block-compressed TPL position, rotation, scale and visibility tracks, as well as character bone tracks from Morpheme NSA/UCA files and their NMB rig mappings.

Search for `sfx__actor_left_obelisk_zone_tpl` to see a compressed scene effect. Named sequences use the time span in the game data. For an animated TPL with no named sequence, **Timeline (30 fps assumed)** plays and exports the keyed frames at 30 fps. A reset sequence with zero duration uses the frame rate of its sibling sequences when they agree, with 30 fps as the fallback. The clip label identifies the timing used. Some effects and cameras contain only animated attachment points. The preview draws their position and orientation, and the IQM stores their joints and frames. Helpers drawn by the viewer are excluded from the exported geometry.

Character menu clips also contain named facial and clothing weights. These weights, the first-person hand control and independent trajectory data are outside the skeletal IQM export. [Measurements and file mappings](docs/QC-scalar-channels.md)

In the tested Steam build 25461848, 118 scene templates from 23 PAKs contain 1,069 compressed object curves. All 122 clips exported through the published MCP server with their expected frame counts, including 31 templates containing only locators.

## Find bot data and game rules

The asset browser includes **Bot Profiles**, **Bot Logic**, **Navigation meshes**, **Traversal links**, **Game Mode Rules** and **Game Mode Scripts**. Search for a difficulty, map, movement type, rule field or script symbol. Open the matching item to inspect the JSON and choose **File → Export** to save it. Each navigation mesh includes its polygon geometry, adjacency and traversal links. Individual links preserve endpoints and explicit movement, direction and cost settings. A null link setting means that the placement inherits its class default. Paths taken by a bot during a specific match depend on the running game.

Rule presets and bot profiles expose typed values from the client's bindings. Script records include the module, imports, classes, symbols and original compiled SSLB payload. This supports inspecting and extracting the shipped client logic. Server-only runtime state and original script source are unavailable in these exports.

## Search and export with an AI client

`Index.Mcp.exe` exposes the local game archives to an MCP client over stdio. The client can call `search_assets`, `list_animation_clips` and `export_asset`. The app can be closed while the server is running.

For Codex, run this once from the repository after building. Substitute your game and export directories.

```powershell
$server = (Resolve-Path '.\artifacts\IndexV2_QC-win-x64\Index.Mcp.exe').Path
codex mcp add quake-assets -- $server --game-dir 'E:\SteamLibrary\steamapps\common\quakechampions' --output-dir 'D:\QC-Exports'
```

In another stdio client, use the same executable as the command and pass the two flags and their directories as four separate arguments. Then try “Find Ranger’s character model and export the default outfit to IQM” or “List the samples in Awoken’s desktop ambient bank and export the first one as Ogg.”

`search_assets` accepts words, an asset kind and a page size. Results carry a stable ID for the exact archive entry or sample, including the bank variant. `export_asset` takes the ID, a format and a relative destination under the export root. Choose a new destination or set `overwrite` to update matching files. Available formats are `iqm` for models, `q3` and `q4` for maps, and `wav`, `ogg` or `mp3` for individual samples and complete banks. Use `bank` for the original bank.

For an animated IQM, call `list_animation_clips(model_id, query)` with a character or weapon ID, then pass the returned `clip_id` alongside the same model ID to `export_asset`. To inspect or export game data, search with `kind` set to `bot_profile`, `bot_logic`, `navigation`, `nav_link` or `game_mode`. Export the exact result with `format="json"`. For example, search for `Awoken teleport` under `nav_link` or `INSTAGIB friendlyFireEnabled` under `game_mode`.

## Export a Quake 3 or Quake 4 map

1. Open a level, then choose **File → Export** in its mesh tab.
2. Select **Quake 3 (.map)** or **Quake 4 (.map)** and an output directory. Enable **Remove LODs** and **Remove Volumes** to exclude alternate detail levels and helper geometry.
3. Set the unit scale and patch limit. The default limit of 12,000 keeps large arenas manageable in an editor. The reducer groups nearby vertices and keeps UVs and material names on the remaining faces. Small features and narrow gaps can change. Select full detail to retain every valid triangle after filtering.
4. To include diffuse textures, enable **Export Textures** and choose your game or mod content directory as the output directory. The map goes in `maps/<level>_q3.map` or `maps/<level>_q4.map`. Loaded diffuse images go in `textures/qc/*.tga`, with matching Quake 4 material definitions in `materials/qc_*.mtr`. Existing shared textures and definitions are reused unless **Overwrite Existing** is enabled. The log lists materials whose diffuse image could not be found.
5. With **Export Textures** disabled, the single `.map` goes directly in the selected directory. Open the map in an editor for the target game. It contains patch surfaces, six enclosing caulk brushes and a provisional player start. Check the spawn and collision, add pickups and triggers, and review material effects before using it for a match.

## Check the preview against installed game data

After building, pass the game folder and one or more exact archive entry names to the preview test. It loads the selected assets through the profile and checks their WPF scene bounds and visible meshes.

```powershell
dotnet run -c Release --project tools/PreviewSmoke -- 'E:\SteamLibrary\steamapps\common\quakechampions' '[scene]\awoken.lg' '[tpl]\cc_ranger.tpl::RANGER_JUMP_FORWARD' '[tpl]\wpn_shotgun_01_00.tpl::shoot'
```

The optional `tools/mcp_smoke.py` check accepts the published MCP executable and the game directory. It uses Python 3's standard library to drive JSON-RPC, decode audio, verify a whole bank, check animated IQMs and inspect bot, rule and navigation exports. It writes its exports to a temporary directory.
