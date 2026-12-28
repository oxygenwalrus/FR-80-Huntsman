# FR-80 Huntsman

A single-seat sixth-generation stealth fighter for **Nuclear Option**, added through the Blueprinter modding framework.
By **Nomad**.

**Version 0.5.35** (flight-test build), built for Nuclear Option 0.35 with the update of 21 December 2026. This is a pre-release. What's new: `RELEASE-NOTES-0.5.35.md`.

## What it adds

- The FR-80 Huntsman, one seat, with its own cockpit and tactical screens.
- Internal weapon bays and hardpoints, with its own weapons built in (below). If the Aryx Weapon Pack is installed, its stores are offered as extra bay
  options (nothing from that pack is included here).
- No vertical tails: yaw comes from the split flaps. A second download keeps the earlier folding tail fins (see Install).
- A tail hook with its cover door, landing gear, and bay doors that wait for the gear. The main bay doors fold in two leaves.
- A belly laser turret (Hades) that also defends against incoming missiles.
- Side-looking radars, a TAC map, the D19 see-through visor and the ARGUS / TALOS combat and missile-defence assistant.
- DIRCM turrets against heat seekers and the ECHO towed radar decoy.
- Spawns on land bases and, if their mods are installed, on the Aryx Supercarrier, the Aryx Helion-class carrier and p2082's Aethel Class carrier.
- Thirteen liveries, among them the squadron schemes BDF Night Demon, PALA Yellow Flight and PALA Red Reaper.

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
| M92 Kestrel | whole-bay pod with 92 Dart II rounds (aircraft, incoming missiles, light vehicles); flares can decoy them |
| Helios, Helios-M, Helios-N | two-stage missile; six datalink re-entry vehicles; nuclear variant |
| Stealth Jammer Pod | low-observable jammer for the wing pylons |
| Hades / Medusa | belly lasers, continuous or pulse fire |

## Install

Needs BepInEx 5 and [Blueprinter](https://github.com/nikkorap/NOBlueprinter-Releases/blob/main/README.md) (`com.nikkorap.blueprinter`) 2.2.0 or newer.

By hand: download `NukeOps_Huntsmen.zip` from the release page and unpack both files (the DLL and `meta.json`) into
`<Nuclear Option>\BepInEx\plugins\com.nikkorap.blueprinter\addons\nukeops.huntsmen\`

Two versions of the aircraft, same features:

| Download | Aircraft |
|---|---|
| `NukeOps_Huntsmen.zip` (0.5.35) | the standard Huntsman, without vertical tails |
| `NukeOps_Huntsmen_with_fins.zip` (0.5.34) | with the folding tail fins; by hand only |

Install one or the other, never both. In multiplayer everyone should use the same one.

The aircraft and its weapons are inside the DLL. Keep only one copy installed, or it registers twice. To remove it, delete the folder.

### Solstice

The Huntsman carries a stealthy 1-megaton nuclear bomb of its own, one per aircraft, in the Whole Bay. Turn on event content in the mission settings to see it. It costs 95 million and takes a
warhead from the airbase's nuclear stockpile. It has not been tested online. Up to 0.5.33 it was a separate add-on: an old `BepInEx\plugins\HuntsmanEvent.dll` is ignored and can be deleted.
Details: `src/NukeOpsPlugin/Solstice/README.md`.

## Flying it

**New to the jet? Read the pilot's guide: `docs/HUNTSMAN-GUIDE.html`.** Download it and open it in a browser; it is one file and works offline. It explains the visor, the
automatic defences and every word they show. It describes the version after 0.5.35.

Keys, all changeable in the settings:

| Key | What it does |
|---|---|
| Fourth mouse button | Tap: accept the offer on the visor. Hold: the task wheel (best weapon, lock threat, highlight radar, view, clear locks) |
| Fifth mouse button (hold) | Full visor |
| \` (left of 1) | Next view: all, air only, ground only, landing. Hold: automatic |
| Z | See-through visor. Hold for its picture modes |
| Insert, Shift + Insert | Release the towed decoy, cut its cable |
| F9 | Visor settings page |
| F6 | Mod settings in flight |

## Settings

Press F1 in game with the BepInEx Configuration Manager, or edit `BepInEx\config\nukeops.huntsmen.cfg` after the first
start. The menu opens on the settings below; tick **Advanced settings** for the rest. The file keeps its own section names, given here in brackets where they differ.

**1. Start here**

| Setting | Default | What it does |
|---|---|---|
| I like Nuclear Option | off | Flies the Huntsman as close to a stock aircraft as possible: none of our assistants, automation or visor. |
| ARGUS and TALOS (`Enabled`) | on | The assistant as a whole. |
| Show the ARGUS visor (`HMD Overlay`) | on | Off only hides it. Warnings on the cockpit screens and the automatic defences keep working. |
| Calm visor (`Adaptive visor`) | on | Leaves optional detail out until you hold the fifth mouse button. |

**2. Automatic defences**

| Setting | Default | What it does |
|---|---|---|
| Automatic defences (`Quick switches`) | **All** | One switch over the four below. All: the jet works all of them. Off: none. Custom: each as its own switch says; switching one of them off picks this for you. |
| Belly laser (HADES) (`Hades Missiles Defence`, `Automatic belly laser`) | on | The belly laser engages missiles fired at this aircraft (missiles only, no other targets). Manual use of the laser is unchanged. |
| Towed decoy (ECHO) (`ECHO Towed Decoy`, `Automatic towed decoy`) | on | Releases a decoy against radar missiles. Two per sortie. |
| Flares and jammer (`Automatic flares and jammer`) | on | Presses the countermeasure button for you. Your own press wins. |
| Turrets against heat missiles (DIRCM) (`Automatic DIRCM`) | on | Breaks the lock of heat seekers. |

**3. Multiplayer (host)**, used only when you host

| Setting | Default | What it does |
|---|---|---|
| Allow automation in multiplayer | **off** | Lets the automatic defences run online for every player with the mod. |
| Everyone uses my settings | on | Players who joined use your choices for the big gameplay switches. |

Among the advanced settings:

| Setting | Default | What it does |
|---|---|---|
| Long-range pulse laser | off | The pulse laser kills aircraft from up to 5 km and damages them up to 12 km. Off: it kills inside 2 km, and the damage falls off to nothing at 8 km. Online only the host's choice counts. |
| Dart II optical fallback | off | Single player only. A Dart II that a flare drew off can find its target again by eye, if the target is ahead of it and in clear view. |
| Mark a radar that tracks you (`Automatic radar highlight`) | on | Marks an enemy radar that tracks you or guides a missile at you. It hides nothing. |
| Custom radar screen | on | Uses the custom TAC map instead of the vanilla radar screen. Takes effect at once. |

## Multiplayer

- The automatic defences (Hades against missiles, DIRCM, the ECHO decoy, auto flares and jammer) are **off online**. They run only if the **host** also has the mod
  and has ticked "Allow automation in multiplayer". A joining player cannot turn them on, and on dedicated and direct-IP servers they stay off.
- Locking a threat for the pilot (quick designate, "lock threat") works in single player only.
- The visor, map and cues show what your own faction is tracking, or what the game's own warnings report.
- Laser damage is worked out by the server, by the server's setting.

## Known issues

- This is a flight-test build; it has not been tested by two players online. Reports from testers are very welcome.
- The model in `model/` is still the RC1 airframe; the released DLL carries the newer one.
- Small see-through spots remain from some angles around the exhaust, around the cockpit and on a damaged airframe.

## Model and liveries

- `model/FR-80_Huntsman.blend` (Blender 5.2) with its textures in `model/textures/`.
- `liveries/` holds the skin maps, the shipped liveries and `FR-80_UV_layout.png`, the painted skin's UV layout
  (black lines on transparent, to lay over a paint layer).

| File | Use |
|---|---|
| `NX_Skin_B.png` | base colour |
| `NX_Skin_Livery_*.png` | the paint schemes of the standard (tailless) aircraft |
| `NX_Skin_AO.png` | ambient occlusion |
| `NX_Skin_MS.png` | metallic and smoothness |
| `NX_Skin_N.png` | normal map |

## Source

`src/NukeOpsPlugin` is the code compiled into the DLL (a BepInEx plugin); `src/NukeOpsPlugin/Solstice` is the Solstice bomb, complete with its model and paint. It compiles against the files of your own game install;
nothing from the game is included. The paths are set in `src/NukeOpsPlugin/NukeOps.NX.csproj`.

The aircraft bundle is not in `src/`: it is the `NukeOps_Huntsmen.nobp` resource embedded in the released DLL. With
that file extracted:

```
dotnet build src/NukeOpsPlugin/NukeOps.NX.csproj -c Release -p:NxVersion=0.5.35 -p:NobpPath=<path to .nobp> -p:NxAssemblyName=NukeOps_Huntsmen -p:NxResourceName=NukeOps_Huntsmen.nobp -p:NxPluginGuid=nukeops.huntsmen "-p:NxPluginTitle=Nuke Ops Huntsmen" -p:DebugType=none -p:DebugSymbols=false -p:IncludeSourceRevisionInInformationalVersion=false "-p:PathMap=<full path to src\NukeOpsPlugin>=src" "-p:NxFeatures=NXF_HADES%3BNXF_HOOKCOVER%3BNXF_HUNTSMEN_WEAPONS%3BNXF_ARGUS%3BNXF_ECHO"
```

At the 0.5.35 commit (`5c50572`), with the bundle from the 0.5.35 DLL, this gives the released file, byte for byte. The source here has moved on since. The version with fins is the same code with its own bundle and `-p:NxVersion=0.5.34`.


## AI assistance

This mod was made with substantial AI assistance: AI agents wrote code and ran the build pipeline, some parts
started as models generated with Meshy, and the squadron badges started as AI-generated pictures.

## Licence

Code: MIT (`LICENSE`). Models, textures and artwork: CC BY 4.0 (`LICENSE-ASSETS`, which also lists third-party terms).

The D19 visor adapts parts of NO-VISR by Astervolans (MIT, with permission); see `src/NukeOpsPlugin/DasAssets/NOTICE.txt`.

Not affiliated with the developers of Nuclear Option.
