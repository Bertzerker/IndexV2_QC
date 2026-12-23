# PAK inspection in the QC profile

The local inspection build adds four groups under **Game data**. They also work with the MCP tool `search_assets`. The reported paths and JSON views are generated in memory from the selected installation. No export is needed.

| Viewer group | MCP kind | What the result means |
|---|---|---|
| PAK directories | `pak_directory` | Up to 200 actual index entries per page. Each entry includes the virtual path, reported size and whether the viewer normally displays it. |
| Load list references | `load_refs` | Selected path tokens from pak.load_list. These include scene files, BIND references and pickup-related templates. The target may be elsewhere or absent. |
| Pickup templates | `pickup_template` | Global client identifiers and object IDs from the BIND directory in initial.pak. The reader uses the pickupItem and backendId string slots observed in build 25461848. It skips unrelated component data. |
| Item clues | `item_clues` | Actor origins from the scene's cd_list, in QC units with Y up. Matches include ItemsPreset and pickup names or properties. Lights and sounds may be offset from items. Check the error field before interpreting an empty list. |

Try searching for **ability_cooldown.tpl**, **PickupItemAbilityCooldownClient**, **ItemsPreset** and **awoken.item-clues**. A page may contain several paths. For a multiword MCP search, different words may match different paths on the same page. Confirm the full path in the JSON view.

## Local checks

Build the Windows viewer and MCP server as described in the repository README. After the build script has initialized LibSaber, run the following command from the repository root.

```powershell
dotnet run --project tools/DirectorySmoke -c Release -- 'E:\SteamLibrary\steamapps\common\quakechampions'
```

The check uses the local Steam build 25461848. It compares all directory rows with their original file nodes and checks the DEFAULT preset, both spawner variants, the cooldown descriptor, load lists and scene reports. The original viewer can remain open in a separate directory.

The open HTML guide is under client/prebuild/chromium/qc-guide-static. The profile's archive loader skips prebuild, including its Chromium resource packs.
