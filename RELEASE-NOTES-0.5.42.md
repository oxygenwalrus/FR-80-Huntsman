# FR-80 Huntsman 0.5.42

For Nuclear Option 0.35 with the update of 21 December 2026 · BepInEx 5 · Blueprinter 2.2.0. Replaces 0.5.35; the list below is everything new since then.

**Install:** download **one** of the files and unpack both files (the DLL and its `meta.json`) into `BepInEx/plugins/com.nikkorap.blueprinter/addons/nukeops.huntsmen/`. Delete the old Huntsman DLL there first.

| Download | What it is |
|---|---|
| `NukeOps_Huntsmen.zip` | 0.5.42, the standard Huntsman: no vertical tails |
| `NukeOps_Huntsmen_0.5.42.dll` | the DLL of the standard Huntsman on its own, the same file as in the zip |
| `NukeOps_Huntsmen_with_fins.zip` | 0.5.43, the same release with the folding tail fins kept |

In multiplayer everyone should use the same file.

## New

- **Engine sound outside the aircraft:** deeper thrust, afterburner crackle and a rush on close passes, over the game's own sound. Turn it off or adjust it in the plugin settings ("Enhanced exterior").
- **Graphics load** setting: the jet asks less of your PC. "Performance" goes further for weaker machines.
- **AI fires missiles in pairs** at a Huntsman whose defences are on.
- **A damage page** that names the lost part.

## Changed

- **Automatic defences are on by default in single player**, under one switch ("Automatic defences").
- **They can now be overwhelmed.** Each DIRCM turret breaks two missiles, then needs about 10 s for each shot to come back, and reaches 4 km. The towed decoy leads two missiles at a time.
- **Sea Wraith** skims lower, looks further ahead at the terrain, attacks ships from several directions at once and has a reworked attack on land targets.
- **Helios-M** shares its targets over datalink.
- Plainer, fighter-style words on the visor and warnings.

## Fixed

- **Helmet display is readable** against bright sky and cloud, and its words no longer run over the gauges or SHOOT.
- **Helios hits its target** instead of passing short of it, and arms in time.
- The DIRCM turrets no longer drop the missile they are tracking.
- The main artificial horizon: pitch lines, bank pointer, flight-path marker and altitude tape move as they should.
- The flight recorder no longer fills the game log.

## Known

- Sea Wraith's attack on a single land vehicle can still miss it.
- The launch verdict (SHOOT, NO ESCAPE and the weapon line) can still lie over the range scale when the target is high and to the right.
- A "FUEL --:-" readout that reads poorly has been reported and is not fixed.

## Multiplayer rules

Unchanged: the automatic defences are **off online** and run only if the **host** has the mod and has ticked "Allow automation in multiplayer", which is off by default. Solstice is offered only in missions that allow event content and has not been tested online.

Flight-test build. Checked in the game by scripted tests, single player. Not flown by hand and not tested by two players online. Reports are very welcome.
