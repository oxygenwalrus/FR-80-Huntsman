# FR-80 Huntsman

![The FR-80 Huntsman above the clouds](docs/img/hero.jpg)

**A tailless sixth-generation stealth fighter for Nuclear Option.** Hide your weapons inside, see the threat coming, and burn down the missile before it arrives.

**Version 0.5.57** (flight-test build) · Nuclear Option 0.35 with the update of 21 December 2026 · by **Nomad**

[**Download**](https://github.com/oxygenwalrus/FR-80-Huntsman/releases/tag/0.5.57) · [**Cockpit guide**](docs/COCKPIT.md) · [**Helmet display guide**](docs/HELMET.md) · [What's new](RELEASE-NOTES-0.5.57.md)

## Why fly it

- **Quiet until you choose not to be.** Internal bays, no vertical tails, and a signature readout that shows what opening up costs you.
- **A crew in your visor.** ARGUS calls the shot, marks the radar that matters, draws the gates that take you into the notch and tells you when you may turn away.
- **Missiles are a problem you can shoot.** The Hades belly laser, DIRCM turrets, a towed decoy, flares and a jammer work together. They can be overwhelmed, so do not get greedy.
- **Its own arsenal,** from dogfight missiles to a two-stage strike weapon that drops on the target from high altitude.
- **It looks and sounds the part:** folding bay doors, a tail hook, carrier operations, its own engine and afterburner sound, and thirteen liveries.

![The Huntsman from below with its bays open](docs/img/belly.jpg)

## Weapons

All built into the one DLL. They appear in the loadout menu with no second mod.

| Weapon | Range | What it is for |
|---|---|---|
| **Archangel** | 7.5 km | infrared dogfight missile |
| **Stratos** | 65 km | radar-guided interceptor; the launch range on the HUD stretches further at height and speed |
| **Maul** | 25 km | optical anti-ground missile |
| **Maul-250** | 18 km | smaller Maul, more of them per bay |
| **Maul-P** | 32 km | 950 kg bunker buster |
| **Sea Wraith** | 150 km | stealth cruise missile for ships and land targets |
| **Helios, Helios-M, Helios-N** | 25 to 250 km | two-stage strike weapon; six re-entry vehicles on a datalink; nuclear variant |
| **M92 Kestrel** | | a whole-bay pod of 92 Dart II rounds against aircraft, incoming missiles and light vehicles; flares can decoy them |
| **Stealth Jammer Pod** | | low-observable jammer for the wing pylons |
| **Hades / Medusa** | | belly lasers, continuous or pulse |

**Solstice**, a stealthy 1-megaton bomb, comes with the aircraft: turn on event content in the mission settings to see it ([details](src/NukeOpsPlugin/Solstice/README.md)). It has not been tested online.

## In the cockpit

[![The cockpit panel](docs/img/cockpit.jpg)](docs/COCKPIT.md)

Damage, flight, radar map, stores and fuel on one wide panel, and a lock-on screen with a launch ladder. **[Read the cockpit guide](docs/COCKPIT.md).**

## In the helmet

[![The helmet display with a missile coming in](docs/img/defend.jpg)](docs/HELMET.md)

Shoot cues, support countdowns, missile arrows with closing clocks and gates to fly through. **[Read the helmet display guide](docs/HELMET.md).**

## Install

Needs BepInEx 5 and [Blueprinter](https://github.com/nikkorap/NOBlueprinter-Releases/blob/main/README.md) (`com.nikkorap.blueprinter`) 2.2.0 or newer.

1. Download `NukeOps_Huntsmen.zip` from the [release page](https://github.com/oxygenwalrus/FR-80-Huntsman/releases/tag/0.5.57).
2. Unpack both files (the DLL and `meta.json`) into `<Nuclear Option>\BepInEx\plugins\com.nikkorap.blueprinter\addons\nukeops.huntsmen\`.
3. Delete any older Huntsman DLL there. Two copies register the aircraft twice.

| Download | Aircraft |
|---|---|
| `NukeOps_Huntsmen.zip` (0.5.57) | the standard Huntsman, without vertical tails |
| `NukeOps_Huntsmen_with_fins.zip` (0.5.58) | with the folding tail fins; by hand only |

Install one or the other, never both. In multiplayer everyone should use the same one.

It spawns on land bases and, if their mods are installed, on the Aryx Supercarrier, the Aryx Helion-class carrier and p2082's Aethel Class carrier. If the Aryx Weapon Pack is installed, its stores are offered as extra bay options. The forward bays, rear bays and wing stations are picked independently.

## Settings

Press F1 in game with the BepInEx Configuration Manager, or edit `BepInEx\config\nukeops.huntsmen.cfg` after the first start.

| Section | Setting | Default | What it does |
|---|---|---|---|
| Quick switches | Automatic defences | All | One switch over the laser, towed decoy, flares, jammer and DIRCM turrets: All, Off or Custom. |
| Quick switches | I like Nuclear Option | off | Flies the Huntsman as close to a stock aircraft as possible: none of our assistants, automation or visor. |
| Hades Missiles Defence | Automatic belly laser | on | The laser engages missiles fired at you, and nothing else. Manual use is unchanged. |
| Hades Missiles Defence | Long-range pulse laser | off | The pulse laser kills aircraft from up to 5 km and damages them up to 12 km. Off: it kills inside 2 km, fading to nothing at 8 km. Online only the host's choice counts. |
| M92 Kestrel | Dart II optical fallback | off | Single player only: a Dart II drawn off by a flare can find its target again by eye. |
| Huntsman Sensor Skin | Locate airborne radars | on | A radar warning from an aircraft also puts it on your team's map. |
| Huntsman Sensor Skin | Long-range optics | on | The all-round optical sensors see moving targets further. |
| Huntsman multiplayer host | weapon caps and allow switches | unlimited, allowed | The host limits what each Huntsman may carry. |
| Cockpit Screens | Custom radar screen | on | Our tactical map instead of the game's radar screen. |
| Multiplayer (host) | Allow automation in multiplayer | **off** | Lets the automatic defences run online for every player with the mod. |
| Multiplayer (host) | Everyone uses my settings | on | Players who joined use your choices for the big gameplay switches. |

There are also settings for **Graphics load** (for weaker PCs) and for the exterior sound.

## Multiplayer

- The automatic defences are **off online**. They run only if the **host** has the mod and has ticked "Allow automation in multiplayer". A joining player cannot turn them on, and on dedicated and direct-IP servers they stay off.
- Locking a threat for the pilot ("lock threat") works in single player only.
- The visor, map and cues show only what your own faction is tracking, or what the game's own warnings report.
- Laser damage is worked out by the server, with the server's setting.

## Known issues

This is a flight-test build, checked in the game by scripted tests in single player. It has not been flown by hand or tested by two players online. Reports are very welcome.

- Weapons have not yet been released from the new racks in the game.
- The launch verdict lying over the range scale, reported earlier, has not been re-checked.
- A "FUEL --:-" readout that reads poorly was reported earlier and has not been re-checked.
- Small see-through spots remain from some angles around the exhaust, around the cockpit and on a damaged airframe.
- The model in `model/` is still the RC1 airframe; the released DLL carries the newer one.

![The Huntsman from above with the burners lit](docs/img/top.jpg)

## Model and liveries

- `model/FR-80_Huntsman.blend` (Blender 5.2) with its textures in `model/textures/`.
- `liveries/` holds the skin maps, the shipped liveries (among them BDF Night Demon, PALA Yellow Flight and PALA Red Reaper) and `FR-80_UV_layout.png`, the painted skin's UV layout (black lines on transparent, to lay over a paint layer).

| File | Use |
|---|---|
| `NX_Skin_B.png` | base colour |
| `NX_Skin_Livery_*.png` | the paint schemes of the standard (tailless) aircraft |
| `NX_Skin_AO.png` | ambient occlusion |
| `NX_Skin_MS.png` | metallic and smoothness |
| `NX_Skin_N.png` | normal map |

## Source

`src/NukeOpsPlugin` is the code compiled into the DLL (a BepInEx plugin); `src/NukeOpsPlugin/Solstice` is the Solstice bomb, complete with its model and paint. It compiles against the files of your own game install; nothing from the game is included. The paths are set in `src/NukeOpsPlugin/NukeOps.NX.csproj`.

The aircraft bundle is not in `src/`: it is the `NukeOps_Huntsmen.nobp` resource embedded in the released DLL. With that file extracted:

```
dotnet build src/NukeOpsPlugin/NukeOps.NX.csproj -c Release -p:NxVersion=0.5.57 -p:NobpPath=<path to .nobp> -p:NxAssemblyName=NukeOps_Huntsmen -p:NxResourceName=NukeOps_Huntsmen.nobp -p:NxPluginGuid=nukeops.huntsmen "-p:NxPluginTitle=Nuke Ops Huntsmen" -p:DebugType=none -p:DebugSymbols=false -p:IncludeSourceRevisionInInformationalVersion=false "-p:PathMap=<full path to src\NukeOpsPlugin>=src" "-p:NxFeatures=NXF_HADES%3BNXF_HOOKCOVER%3BNXF_HUNTSMEN_WEAPONS%3BNXF_ARGUS%3BNXF_ECHO"
```

Use the bundle from the 0.5.57 DLL. The version with fins is the same code with its own bundle and `-p:NxVersion=0.5.58`.

## AI assistance

This mod was made with substantial AI assistance: AI agents wrote code and ran the build pipeline, some parts started as models generated with Meshy, and the squadron badges started as AI-generated pictures.

## Licence

Code: MIT (`LICENSE`). Models, textures and artwork: CC BY 4.0 (`LICENSE-ASSETS`, which also lists third-party terms).

The D19 visor adapts parts of NO-VISR by Astervolans (MIT, with permission); see `src/NukeOpsPlugin/DasAssets/NOTICE.txt`.

Not affiliated with the developers of Nuclear Option.
