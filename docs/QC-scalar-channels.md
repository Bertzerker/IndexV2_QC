# Scalar animation channels in Quake Champions

The x64 Morpheme clips in Steam build 25461848 carry named scalar tracks alongside bone animation. Menu characters use these tracks for facial expressions and clothing correctives. The game also stores a named hand control. Its downstream constraint remains unidentified.

## What the tracks drive

| Asset and rig | Measurement |
| --- | --- |
| Ranger menu idle, `RANGER_IDLE_1_untitled_e81b41ac.nsa`, rig `0x2469bcc9` | All 149 distinct rig-channel suffixes match length-prefixed shape names in `shared.pak/[tpl]/mm_ranger.tpl` byte for byte. `HeadBlendShapes.Chin` and `angelicHeadVABlendShape.Chin_angelic` have identical 458-frame curves peaking at 0.607045. The TPL names are `Chin` and `Chin_angelic`. Other tracks target lips, eyelids and brows. |
| Anarki menu, rig `0xe56a7f53` | The rig lists 3 belt, 23 bandana and 2 pants channels. In `ANARKI_SELECTION_2_SPECIAL_un_9ebcd11b.nsa`, `LoreBandanaBlendShapes.lDogUp_bandanalore` spans −0.484351 to 1.999510 and `PantsBlendShapes.pants_bscorrect_R` spans 0.017148 to 0.999995. In `ANARKI_DETAILED_VIEW_untitled_3f8ee7a9.nsa`, `mortalBeltBlendshape.belt_bs_03` peaks at 1.000000. All three suffixes occur in `mm_anarki.tpl`. Preserve the source range when exporting weights. |
| First-person hands, rig `0x73426846` | `HANDR.blendOrient1` is the only scalar name. Of the 27 bound clips, 23 hold 1 and three hold 0. In `ABILITY_untitled_9d457e43.nsa` (source `HANDS/ABILITY/ENGINEER/ABILITY.xmd`), frames 0–26 hold 0 and frames 27–29 hold 1 at 30 Hz, within quantization error. The Engineer and Clutch hand TPLs contain the bone name `HANDR`. Neither contains the attribute name `blendOrient1`. Preserve it as a control curve unless its constraint is known. |

The gameplay bundle named `ranger.mrbundle` also binds `HANDR.blendOrient1` on rig `0xbe86a0c4`. Its 151 clips hold 1. Their source paths belong to Clutch (107) and gore animations (44). The turret and drone bundles have no mapped scalar tracks.

Weapon TPLs have a separate, explicit per-object visibility spline. In `wpn_shotgun_01_00.tpl` it ranges from 0 to 1 on `Object0015`, and in `wpn_lightning_gun_01_00.tpl` it ranges from 0 to 1 on `sfx_pipka_geom`. Index applies this value to the animated object's local scale so that the part can disappear in both the viewport and an IQM.

## Reproducing the binding

Read `[morpheme]\_\main_menu.mrbundle` from `initial.pak` and open its `main_menu.nmb` member. The same procedure applies to `ranger` and `fp_mans_hands`. Offsets below are decimal and little-endian. `Q(p)` reads a 64-bit offset, `U(p)` an unsigned 32-bit integer and `H(p)` an unsigned 16-bit integer. Each NMB packet starts a new address space.

1. Use the network's animation-set attributes to join the clip file index, rig ID and RigToAnimMap packet ID. The type-13 filename and XMD tables identify the source clip. The traversal is implemented in [MorphemeBundle.cs](../src/Profiles/Index.Profiles.QuakeChampions/Meshes/MorphemeBundle.cs).
2. In the type-1 rig packet, `u = Q(40)` locates the user-channel directory. `U(u)` is the count and `Q(u+8)` locates its name table within the packet. For table start `t`, name offsets start at `t+Q(t+8)` and the string pool starts at `t+Q(t+16)`. The rig default buffer `a = Q(u+16)` holds `U(a+16)` floats at `a+Q(a+24)`. All inspected scalar defaults were zero.
3. In the type-2 map packet, `m = Q(32)`, `U(m+16)` is the scalar entry count and `m+Q(m+24)` locates the entries. For mode `U(0) = 1`, read a rig index per animation index. For mode 0, read explicit uint16 pairs in (rig index, animation index) order. Use zero-based scalar indices for both NSA and UCA. Five cross-rig bindings of a Ranger idle contain 536 clip tracks without a mapped target in total. Skip gaps in sparse bindings.

## Reading the weights

**NSA** uses clip type 2 at offset 4. Each channel map starts with a uint16 count followed by that many uint16 animation indices.

- For the static block `b = Q(160)`, read `U(b+8)` scalar indices through `Q(56)`. Read the offset and scale as two floats at `b+60` and the uint16 values at `b+Q(b+88)`. A constant weight is `offset + scale * value`.
- For the sampled section `s = Q(168)`, `U(s)` is the frame count and `n = U(s+12)` is the scalar count. Use the channel map at `Q(80)`. Packed uint16 samples start at `s+Q(s+48)` with a four-byte-aligned frame stride of `align4(2*n)`. Per-track metadata at `s+Q(s+56)` stores a mean byte and a quantization-set index. Read the mean offset and scale at 112 and 116. The `U(128)` offset/scale pairs at `Q(152)` are floats. Expand each sample as `meanOffset + meanByte*meanScale + setOffset + sample*setScale`.

**UCA** uses clip type 4 at offset 4. `U(48)` counts scalar channels. `Q(72)` locates their constant float values. The `U(52)` sampled animation indices at `Q(96)` match the second index list at `Q(104)` in all nine inspected UCA clips. In section `s = Q(32)`, read `U(s)` frames of `U(s+32)` floats from `s+Q(s+40)`, ordered by sampled index within each frame. These values replace the constants for the listed indices.

## Numerical cross-check

Two Keel clips have NSA and UCA members with the same XMD source path and rig `0x0e90e441`. Associate curves by rig name, expand static weights across the clip and compare every frame. Shifting the scalar channel index by one provides an independent check on indexing.

| Source | NSA / UCA member suffixes | Weights compared | Maximum absolute error | RMS error | RMS with index shifted by one |
| --- | --- | ---: | ---: | ---: | ---: |
| `KEEL_SELECTION_2_SPECIAL.xmd` | `b43768a8` / `37085019` | 82 × 185 | 0.00001600 | 0.00000405 | 0.461 |
| `KEEL_IDLE_1.xmd` | `849ccacb` / `7a3f27a` | 82 × 977 | 0.00000764 | 0.00000100 | 0.178 |

The menu scan resolved 52,260 scalar bindings across 337 distinct clip files. This measures named animation data. Applying it to vertices also requires the matching model object's shape deltas.
