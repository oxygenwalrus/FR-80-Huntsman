# FR-80 Huntsman

A single-seat sixth-generation stealth fighter for **Nuclear Option**, added through the Blueprinter modding framework.
By **Nomad**.

**Version 0.5.24** (flight-test build), built for Nuclear Option 0.35. This is a pre-release. What's new: `RELEASE-NOTES-0.5.24.md`.

## What it adds

- The FR-80 Huntsman, one seat, with its own cockpit and tactical screens.
- Internal weapon bays and hardpoints, with its own weapons built in (below). If the Aryx Weapon Pack is installed, its stores are offered as extra bay
  options (nothing from that pack is included here).
- Folding tail fins, a tail hook with its cover door, landing gear, and bay doors that wait for the gear. The main bay doors fold in two leaves.
- A belly laser turret (Hades) that also defends against incoming missiles.
- Side-looking radars, a TAC map, the D19 see-through visor and the ARGUS / TALOS combat and missile-defence assistant.
- DIRCM turrets against heat seekers and the ECHO towed radar decoy.
- Spawns on land bases and, if their mods are installed, on the Aryx Supercarrier, the Aryx Helion-class carrier and p2082's Aethel Class carrier.
- Several liveries.

## Weapons included

These are part of the one DLL and appear in the loadout menu; no second mod is needed.

| Weapon | What it is |
|---|---|
| Archangel | short-range infrared dogfight missile |
| Stratos | radar-guided interceptor, 65 km |
| Maul | optical anti-ground missile, 25 km |
| Maul-250 | smaller Maul, more per bay |
| Maul-P | 950 kg bunker buster |
| Sea Wraith | stealth anti-ship and land-attack cruise missile, 150 km |
| M92 Kestrel | whole-bay pod with 92 Dart II rounds (aircraft, incoming missiles, light vehicles) |
| Helios, Helios-M, Helios-N | two-stage missile; six datalink re-entry vehicles; nuclear variant |
| Stealth Jammer Pod | low-observable jammer for the wing pylons |
| Hades / Medusa | belly lasers, continuous or pulse fire |

## Install

Needs BepInEx 5 and [Blueprinter](https://github.com/nikkorap/NOBlueprinter-Releases/blob/main/README.md) (`com.nikkorap.blueprinter`) 2.2.0 or newer.

By hand: download `NukeOps_Huntsmen.zip` from the release page and unpack both files (the DLL and `meta.json`) into
`<Nuclear Option>\BepInEx\plugins\com.nikkorap.blueprinter\addons\nukeops.huntsmen\`

The aircraft and its weapons are inside the DLL. Keep only one copy installed, or it registers twice. To remove it, delete the folder.

## Settings

Press F1 in game with the BepInEx Configuration Manager, or edit `BepInEx\config\nukeops.huntsmen.cfg` after the first
start. Section **Hades Missiles Defence**:

| Setting | Default | What it does |
|---|---|---|
| Automatic missile defence | **off** | The belly laser engages missiles fired at this aircraft (missiles only, no other targets). **Single player only:** it never runs in multiplayer. Manual use of the laser is unchanged. |

Section **Cockpit Screens**:

| Setting | Default | What it does |
|---|---|---|
| Custom radar screen | on | Uses the custom TAC map instead of the vanilla radar screen. Takes effect at once. |

## Known issues

- This is a single-player flight-test build; multiplayer and the carrier spawns have not been checked in game. Reports from testers are very welcome.
- The model in `model/` is still the RC1 airframe; the released DLL carries the newer one.
- Small see-through spots remain from some angles around the exhaust, around the cockpit and on a damaged airframe.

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
dotnet build src/NukeOpsPlugin/NukeOps.NX.csproj -c Release -p:NxVersion=0.5.24 -p:NobpPath=<path to .nobp> -p:NxAssemblyName=NukeOps_Huntsmen -p:NxResourceName=NukeOps_Huntsmen.nobp -p:NxPluginGuid=nukeops.huntsmen "-p:NxPluginTitle=Nuke Ops Huntsmen" -p:DebugType=none -p:DebugSymbols=false "-p:NxFeatures=NXF_HADES%3BNXF_HOOKCOVER%3BNXF_HUNTSMEN_WEAPONS%3BNXF_ARGUS%3BNXF_ECHO"
```


## AI assistance

This mod was made with substantial AI assistance: AI agents wrote code and ran the build pipeline, and some parts
started as models generated with Meshy.

## Licence

Code: MIT (`LICENSE`). Models, textures and artwork: CC BY 4.0 (`LICENSE-ASSETS`, which also lists third-party terms).

The D19 visor adapts parts of NO-VISR by Astervolans (MIT, with permission); see `src/NukeOpsPlugin/DasAssets/NOTICE.txt`.

Not affiliated with the developers of Nuclear Option.
