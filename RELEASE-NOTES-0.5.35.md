# FR-80 Huntsman 0.5.35

For Nuclear Option 0.35 with the update of 21 December 2026 · BepInEx 5 · Blueprinter 2.2.0. Replaces 0.5.33; the list below is everything new since [0.5.31](https://github.com/oxygenwalrus/FR-80-Huntsman/releases/tag/0.5.31).

**Install:** download **one** of the files and unpack both files (the DLL and its `meta.json`) into `BepInEx/plugins/com.nikkorap.blueprinter/addons/nukeops.huntsmen/`. Delete the old Huntsman DLL there first.

| Download | What it is |
|---|---|
| `NukeOps_Huntsmen.zip` | 0.5.35, the standard Huntsman: no vertical tails |
| `NukeOps_Huntsmen_0.5.35.dll` | the DLL of the standard Huntsman on its own, the same file as in the zip |
| `NukeOps_Huntsmen_with_fins.zip` | 0.5.34, the same version with the folding tail fins kept |

In multiplayer everyone should use the same file.

## Changed since 0.5.33

- **Solstice is now part of the Huntsman.** No separate download. If you installed the add-on, `BepInEx/plugins/HuntsmanEvent.dll` is ignored now and can be deleted.

## New

- **Solstice, a stealthy 1-megaton bomb** for the Whole Bay, one per aircraft, with its own model and detonation. It appears only when **event content** is turned on in the mission settings. It costs 95 million, has a very small radar signature, and takes one warhead from the airbase's nuclear stockpile.
- **New models and paint for the weapons:** Archangel, Stratos, Sea Wraith, Maul, Maul-250, Maul-P, Helios, Helios-M with its re-entry vehicle, and Helios-N. Damage and range are unchanged.
- **Dart II fits its tube.** The round is shorter and thicker, so all 92 sit inside the Kestrel pod.
- **Flares can decoy the Dart II in single player too**, as they already did online, and a decoyed round does not find its target again. The setting "Dart II optical fallback" (section "M92 Kestrel", default: off, single player only) lets it look again by eye.
- **Earlier, smoother take-off.** The nose comes up sooner and the aircraft lifts off gradually instead of all at once. In simulation it leaves the ground near 290 km/h, about 90 km/h earlier.

## Fixed

- Main bay: a stray part inside the bay and cyan patches on the ends of the doors are gone.
- A Dart II no longer passes through the fuselage when it is launched.

## Multiplayer rules

Unchanged: the automatic defences are **off online** and run only if the **host** has the mod and has ticked "Allow automation in multiplayer", which is off by default. Solstice is offered only in missions that allow event content and has not been tested online.

Flight-test build. Both versions were started in the game, offline. The nine missiles with new models were carried and launched, and Solstice was dropped and detonated. Not tried yet: a flight by hand, so the new take-off is the first thing to look at. Not tested by two players online. Reports are very welcome.
