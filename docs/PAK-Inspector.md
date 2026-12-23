# PAK inspection in the QC profile

The local inspection build adds five groups under **Game data**. They also work with the MCP tool `search_assets`. The reported paths and JSON views are generated in memory from the selected installation. No export is needed.

| Viewer group | MCP kind | What the result means |
|---|---|---|
| PAK directories | `pak_directory` | Up to 200 actual index entries per page. Each entry includes the virtual path, reported size and whether the viewer normally displays it. |
| PAK files | `pak_entry` | One result per archive and path. Results link to an existing preview where available. PAK metadata shows the archive, internal path, size and preview target. |
| Load list references | `load_refs` | Selected path tokens from pak.load_list. These include scene files, BIND references and pickup-related templates. The target may be elsewhere or absent. |
| Pickup templates | `pickup_template` | Global client identifiers and object IDs from the BIND directory in initial.pak. The reader uses the pickupItem and backendId string slots observed in build 25461848. It skips unrelated component data. |
| Item clues | `item_clues` | Actor origins from the scene's cd_list, in QC units with Y up. Matches include ItemsPreset and pickup names or properties. Lights and sounds may be offset from items. Check the error field before interpreting an empty list. |
| Scene objects | `scene_objects` | Lists actors, class defaults, model references and sm_obj_tbl bindings. The 3D preview uses the same actor transforms. Bindings are listed separately to avoid rendering extra instances of light geometry. |

The PAK directory field **hasViewer** indicates a standalone editor. Check **sceneUse** for dependencies of the map preview and inspection views. In QC build 25461848 the resource header moves the actor and class counts to byte 96. Reading them at byte 64 silently produced empty lists. The shared scene reader now follows the length at byte 60.

On Awoken the 423 actors and 25 classes yield 106 model references. Of those, 22 are local and 84 resolve in shared.pak. The preview test compares each reference's name and world translation to the resulting scene node. It found 88 instances with geometry and 18 meshless camera, podium and lighting helpers. The 22 table bindings are independent of the 22 local references. The viewer does not simulate dynamic spawns or evaluate gameplay scripts.

In the normal Data Explorer search box, submit a filename or path such as `[ps]\_\binary_descs_client.bindsc` or `[hkx]/amd64/anarki_board_01.hkx`. Expand **Game data** and the matching **PAK files** group for the archive. Backslashes, forward slashes and doubled JSON backslashes are accepted. Search terms such as `shared.pak .hkx` narrow the results by archive and extension.

A double-click opens the existing editor for previewable entries. The database and `.tpl_data` entries for `cc_hands_*` lead to the corresponding model under `[tpl]`. Choose **PAK metadata** in the context menu to inspect the clicked entry itself. The **Open related model** action on `[hkx]\amd64\anarki_board_01.hkx` opens `[tpl]\anarki_board_01.tpl`. The HKX entry retains its own metadata view.

Try searching for **ability_cooldown.tpl**, **PickupItemAbilityCooldownClient**, **ItemsPreset** and **awoken.item-clues**. A page may contain several paths. For a multiword MCP search, different words may match different paths on the same page. Confirm the full path in the JSON view.

## Local checks

Build the Windows viewer and MCP server as described in the repository README. After the build script has initialized LibSaber, run the following command from the repository root.

```powershell
dotnet run --project tools/DirectorySmoke -c Release -- 'E:\SteamLibrary\steamapps\common\quakechampions'
```

The check uses the local Steam build 25461848. It compares all directory rows with their original file nodes and checks the DEFAULT preset, both spawner variants, the cooldown descriptor, load lists and scene reports. The original viewer can remain open in a separate directory.

The open HTML guide is under client/prebuild/chromium/qc-guide-static. The profile's archive loader skips prebuild, including its Chromium resource packs.

## Scene preview check

The QC profile now resolves scene-specific templates and textures directly in the current PAK before looking for shared resources. Registering another level first used to replace identically named camera and podium templates in Awoken. The LibSaber patch also reads the 16-bit length-prefixed read-only affixes present in several Awoken plant templates.

Run the preview check twice to exercise both archive orders. The test loads the viewer's scene and mesh editor in memory. It checks actor names, translations, meshes and source archives.

```powershell
$qc = 'E:\SteamLibrary\steamapps\common\quakechampions'
dotnet run --project tools/PreviewSmoke -c Release -r win-x64 -- $qc '[scene]\awoken.lg'
dotnet run --project tools/PreviewSmoke -c Release -r win-x64 -- $qc --reverse '[scene]\awoken.lg'
```

In build 25461848 both orders gave 106 matching instances, 2,115 visible meshes and 95 texture previews. With reverse registration, the checks also matched all 54 references on Tower of Koth Duel, 56 on Corrupted Keep and 197 on Blood Covenant. The directory check covered 29 scenes including the menu, with 10,816 actors, 664 class definitions, 2,819 model references and 1,032 separate table bindings. No placement of a cooldown pickup was identified by name in these lists.
