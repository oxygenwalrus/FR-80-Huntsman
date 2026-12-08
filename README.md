# FR-80 Huntsman

A single-seat sixth-generation stealth fighter for **Nuclear Option**, added through the Blueprinter modding framework.
By **Nomad**.

**Release candidate 1** (version 0.4.75), built for Nuclear Option 0.34.6. This is a pre-release.

## What it adds

- The FR-80 Huntsman, one seat, with its own cockpit and tactical screens.
- Internal weapon bays and hardpoints. If the Aryx Weapon Pack is installed, its stores are offered as extra bay
  options (nothing from that pack is included here).
- Folding tail fins, a tail hook with its cover door, landing gear, and bay doors that wait for the gear.
- A belly laser turret.
- Several liveries.

## Install

Needs BepInEx 5 and [Blueprinter](https://github.com/nikkorap/NOBlueprinter-Releases/blob/main/README.md) (`com.nikkorap.blueprinter`) 2.0.1 or newer.

By hand: put the DLL from the release page in its own folder under
`<Nuclear Option>\BepInEx\plugins\com.nikkorap.blueprinter\addons\nukeops.huntsmen\`

The aircraft is inside the DLL. Keep only one copy installed, or it registers twice. To remove it, delete the folder.

## Settings

Press F1 in game with the BepInEx Configuration Manager, or edit `BepInEx\config\nukeops.huntsmen.cfg` after the first
start. Section **Hades Missiles Defence**:

| Setting | Default | What it does |
|---|---|---|
| Automatic missile defence | on | The belly laser engages missiles fired at this aircraft (missiles only, no other targets). Manual use of the laser is unchanged. |
| Automatic missile defence in multiplayer | **off** | Lets the automatic defence also work in multiplayer. Needs the setting above to be on. |

Section **Cockpit Screens**:

| Setting | Default | What it does |
|---|---|---|
| Custom radar screen (WIP) | **off** | Uses the work-in-progress custom tactical radar map instead of the vanilla radar screen. Takes effect at once. |

## Known issues in RC1

- Version 0.4.75 has not been flight-tested in game yet (0.4.74, the current download, has).
- Small see-through spots remain from some angles around the exhaust and on a damaged airframe.

## Model and liveries

- `model/FR-80_Huntsman.blend` (Blender 5.2) with its textures in `model/textures/`.
- `liveries/` holds the skin maps, the shipped liveries and `FR-80_UV_layout.png`, the painted skin's UV layout
  (black lines on transparent, to lay over a paint layer).

| File | Use |
|---|---|
| `NX_Skin_B.png` | base colour |
| `NX_Skin_Livery_*.png` | the shipped paint schemes |
| `NX_Skin_AO.png` | ambient occlusion |
| `NX_Skin_MS.png` | metallic and smoothness |
| `NX_Skin_N.png` | normal map |

## Source

`src/` is the code compiled into the DLL (a BepInEx plugin). It compiles against the files of your own game install;
nothing from the game is included. The paths are set in `src/NukeOpsPlugin/NukeOps.NX.csproj`.

The aircraft bundle is not in `src/`: it is the `NukeOps_Huntsmen.nobp` resource embedded in the released DLL. With
that file extracted:

```
dotnet build src/NukeOpsPlugin/NukeOps.NX.csproj -c Release -p:NxVersion=0.4.75 -p:NobpPath=<path to .nobp> -p:NxAssemblyName=NukeOps_Huntsmen -p:NxResourceName=NukeOps_Huntsmen.nobp -p:NxPluginGuid=nukeops.huntsmen "-p:NxPluginTitle=Nuke Ops Huntsmen" -p:DebugType=none -p:DebugSymbols=false "-p:NxFeatures=NXF_HADES%3BNXF_HOOKCOVER"
```

Adding `-p:SourceRevisionId=d95fdd4b4f0efd9809d3388da974a758a11ee455` reproduces the 0.4.74 DLL byte for byte
(.NET SDK 8.0.418).

## AI assistance

This mod was made with substantial AI assistance: AI agents wrote code and ran the build pipeline, and some parts
started as models generated with Meshy.

## Licence

Code: MIT (`LICENSE`). Models, textures and artwork: CC BY 4.0 (`LICENSE-ASSETS`, which also lists third-party terms).

Not affiliated with the developers of Nuclear Option.
