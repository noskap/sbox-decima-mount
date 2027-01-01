# Decima Engine mount for s&box

Brings models from **Death Stranding Director's Cut** and **Death Stranding 2: On the Beach** into s&box, read at run
time from your own installed Steam copies. No models, textures or other game files are included in this repository.

> **Early version.** Models from both games load in s&box. The Prologue, Eastern, Central and Western regions, the three war nightmares, the Beach and the firing range can be opened as maps.

## Features

| Feature | Death Stranding DC | Death Stranding 2 | Notes |
|---|---|---|---|
| Characters and creatures | Yes | Yes | Assembled from their parts, as in the game |
| Vehicles, weapons and items | Yes | Yes | As models only: they can't be driven or fired |
| Props and buildings | Yes | Yes | |
| Textures and materials | Partly | Partly | Colour, normal, roughness, reflectance, occlusion, cut-outs and glow. See the known problems |
| Skeletons and skinning | Yes | Yes | Up to 255 bones; the least used ones are merged into their parents |
| Body groups | Yes | Yes | Switch parts such as hoods, masks and gear on and off |
| Collision | Yes | Yes | Approximate shapes made from the model; bullets hit the exact surface |
| Original names | Yes | Partly | Death Stranding 2 doesn't store any. See the known problems |
| Maps | Prologue, Eastern, Central, Western, WW1, WW2, Vietnam, the Beach and the firing range | No | Ground, water, and the rocks, plants, concrete and buildings placed on them. The ground and the sea carry on past the last tile. The Central Region is experimental |
| Animations | No | No | Models stand in their rest pose |
| Facial animation | No | No | |
| Ragdolls | Yes | Yes | Fitted to the skeleton and skin. Spawn a character or creature and it falls as a ragdoll |
| Sounds and music | No | No | |
| Outfit and colour variations | No | No | Only what is built into each model |
| Particles and effects | No | No | |
| Playable characters, NPCs, working weapons and vehicles | No | No | |

About 16,900 models are listed for Death Stranding Director's Cut and 30,100 for Death Stranding 2.

## Install

You need Windows, s&box, and at least one of the games, all installed through Steam. They can be in different Steam
libraries.

1. Download or clone this repository.
2. Close s&box, then double-click `install.bat`.
3. Start s&box and enable the Death Stranding mounts.

The installer finds s&box in your Steam libraries by itself, builds the mount with s&box's own compiler and copies it to
`<s&box>\mounts\DecimaEngine`. Only if it says it can't find s&box, tell it where yours is:

```powershell
.\install.bat -SboxDir "<your Steam library>\steamapps\common\sbox"
```

To update, get the latest version and run the installer again. To remove the mount, run `.\install.bat -Uninstall`.

## Finding models

| Folder | Holds |
|---|---|
| `assembled/` | Whole characters, creatures, vehicles, weapons and items. Start here |
| `building_blocks/`, `compound_blocks/`, `prefabs/` | Props, scenery and buildings |
| `maps/prologue`, `maps/eastern`, `maps/central`, `maps/western`, `maps/ww1`, `maps/ww2`, `maps/vietnam`, `maps/beach`, `maps/firingrange` | The prologue landscape, the Eastern, Central and Western regions, Cliff's three war nightmares, the Beach and the Director's Cut firing range, as maps. The Central Region is experimental: see the warnings below |
| `worlds/` | Pieces of level geometry (Death Stranding Director's Cut) |
| `parts/` | Single parts of assembled models, for developers |
| `unnamed/` | Models whose name couldn't be worked out (Death Stranding 2) |

In Death Stranding 2, several models often share a name and are numbered, the most detailed first. So
`assembled/characters/sam_sam/01` is Sam in full gear, and high numbers are often a single piece of clothing.

## Names that don't match the files

Death Stranding Director's Cut keeps some old or shortened names. These are the ones that are easy to misread.

| Name in the files | What it actually is |
|---|---|
| `_l000_area00` | The prologue landscape, not the Eastern Region |
| `_l100_area01` | The Eastern Region |
| `_l200_area02` | The Central Region |
| `_l400_area04` | The Western Region. There is no `_l300_area03` world |
| `ut_ui_map_icon_area03` | The Western Region's map icon. The Western map button uses this texture |
| `ut_ui_map_icon_area04terminal` | A terminal marker, not the Western Region icon |
| `_l500_warrior01`, `_l510_warrior02`, `_l520_warrior03` | The WW1, WW2 and Vietnam nightmares |
| `wwo`, `wwt`, `wvt`, `wwa` | Soldier models: WW1, WW2, Vietnam, and the Afghan soldier. These are not the map folders |
| `_l600_beach01` | The Beach, including the ending scenes |
| `_l700_frange01` | The Director's Cut firing range |
| `_grfg_` | The green figure collectibles |

## Known problems

- **Death Stranding 2 names** are worked out from the paths of the textures each model uses. About 11,000 of the 30,100
  couldn't be named that way.
- **Game updates** to Death Stranding 2 can make names wrong or models go missing. The mount logs a warning when the game
  isn't the version the list was made from (1.10.89.0).
- **Empty or untextured models:** about 1,600 Death Stranding 2 models have nothing in them that can be drawn, and about
  2,600 have no colour texture.
- **Fur** in Death Stranding 2 looks patchy, for example on the wallaby.
- **Layered scenery** in Death Stranding Director's Cut uses only one of its layers, without tiling.
- **Large textures** are limited to 2048 pixels a side.
- **The maps** are ground, water and placed scenery, including buildings and props from the mission scenes. Water is drawn with the game's own meshes, coloured and rippled here rather than with the game's water shader. Rocks, cliffs, trees and buildings are solid near the camera. Grass, moss and snow marks are walked through. Grass placed for cutscenes, weather, and building interiors are left out. The game stores no ground past the last tile, so the border is carried outward and the sea continues where that border is underwater. The firing range shows the training course: the other combat simulations rebuild the same ground.
- **The Central Region is experimental.** Treat it as such. It takes a few minutes to open, needs at least 20 GB of RAM, and runs at about 5 to 15 FPS.

## Development

| Path | What it is |
|---|---|
| `Code/Formats` | Readers for the games' files, and the code that puts models together. Doesn't depend on s&box |
| `Code/Mounts`, `Code/Resource` | The two mounts, and the s&box model loader |
| `Code/Generated` | The type tables of both games and the Death Stranding 2 name list. Needed to build |
| `Assets/shaders` | The surface shader |
| `tools/make_types.py` | Remakes the type tables. Needs Decima Workshop and Odradek cloned into `ref/` |
| `tools/probe` | Inspects, checks and renders models without s&box. `ds2names` remakes the name list |
| `tools/hosttest` | Loads the installed mount in s&box's test host, without a window |

The probe and the host test have the games' folders written into their source, so change those to yours first.

## Licence and credits

GPL-3.0, see [LICENSE](LICENSE). This builds on the work of Decima Workshop, Odradek, ooz and sbox-mgsv-mount:
[CREDITS.md](CREDITS.md) says who made them and what each was used for.

This is a fan project. It has no connection to the owners or makers of the games.
