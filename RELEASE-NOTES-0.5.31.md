# FR-80 Huntsman 0.5.31

For Nuclear Option 0.35 with the update of 21 December 2026 · BepInEx 5 · Blueprinter 2.2.0. Everything new since [0.5.24](https://github.com/oxygenwalrus/FR-80-Huntsman/releases/tag/0.5.24).

**Install:** download **one** of these and unpack both files (the DLL and its `meta.json`) into `BepInEx/plugins/com.nikkorap.blueprinter/addons/nukeops.huntsmen/`. Delete the old Huntsman DLL there first.

| Download | Aircraft |
|---|---|
| `NukeOps_Huntsmen.zip` | 0.5.31, the standard Huntsman: no vertical tails |
| `NukeOps_Huntsmen_with_fins.zip` | 0.5.30, the same version with the folding tail fins kept |

In multiplayer everyone should use the same one.

## New

- **Tailless Huntsman.** The standard aircraft no longer has the folding tail fins; yaw comes from the split flaps. Badges moved to the engine pods and wings.
- **Three squadron liveries:** BDF Night Demon, PALA Yellow Flight and PALA Red Reaper, each with its own badge.
- **Pulse laser reworked.** Held on an aircraft it destroys it inside 2 km. Beyond that the damage falls off, to nothing at 8 km. The setting "Long-range pulse laser" (default: off) brings kills up to 5 km and damage up to 12 km; online the host's choice counts.
- **Host settings for multiplayer** (see below), a quick "I like Nuclear Option" switch for a near-stock Huntsman, and a tidier F1 menu.
- **Visor:** the see-through view opens sooner, fades longer and covers the wings. Symbols on the helmet display stay readable on bright sky. Clearer thermal picture.
- Hades roll gate on the visor: shows how far to roll so the laser can see the missile.
- Workshop tag for Huntsman livery uploads, and something rare on the boot screen.

## Fixed

- The lasers did no damage after the game update of 21 December.
- The lasers no longer fire through the own aircraft.
- The visor's runway outline sits on the runway instead of floating above it.
- The jet blast deflectors of the Aryx carriers ignored the Huntsman because of its length; it is now accepted.
- The Kestrel's Dart II rounds work in multiplayer; flares can decoy them there.
- The second rail of the twin Stratos and Archangel racks is back.

## Multiplayer rules

The automatic defences (Hades against missiles, DIRCM, the ECHO decoy, auto flares and jammer) are **off online**. They run only if the **host** has the mod and has ticked "Allow automation in multiplayer", which is off by default. A joining player cannot turn them on, and they stay off on dedicated and direct-IP servers.

Flight-test build. Both versions were started in the game, offline: every livery loads and both lasers hit. Not yet seen in flight: a carrier launch with the deflector up, and the new runway outline. Not tested by two players online. Reports are very welcome.
