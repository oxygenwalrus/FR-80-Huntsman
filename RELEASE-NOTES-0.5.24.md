# FR-80 Huntsman 0.5.24

For Nuclear Option 0.35 · BepInEx 5 · Blueprinter 2.2.0. Everything new since [RC1 0.4.86](https://github.com/oxygenwalrus/FR-80-Huntsman/releases/tag/0.4.86).

**Install:** download `NukeOps_Huntsmen.zip` and unpack both files (the DLL and its `meta.json`) into `BepInEx/plugins/com.nikkorap.blueprinter/addons/nukeops.huntsmen/`. Keep only one Huntsman folder in `addons/` (remove any old `nukeops.huntsmen` or `NukeOps_Huntsmen` first). Manual single-player pre-release; NOMNOM may still list 0.4.86.

## Major features

**Side-looking radars.** The Huntsman now has working radars in its sides as well as its nose. Their live coverage sectors are drawn on the TAC map and disappear when you switch the radar off.

**ARGUS missile defence.** ARGUS tracks up to eight incoming missiles and gives one instruction at a time: let the laser take it, roll, notch, beam, hide behind terrain, turn away or break. It plans around the laser's charge, the decoy and the terrain. Steering gates on the visor show the course to fly.

**DIRCM turrets.** Three retractable turrets (one on the spine, two under the belly) aim at heat-seeking missiles and break their lock.

**ECHO towed decoy.** Two radar decoys per sortie. The decoy trails on a cable and pulls radar missiles away from the aircraft. Press **Insert** (or select TOW) to deploy it and **Shift + Insert** to cut it.

**D19 see-through visor.** Look through the airframe in focused, panoramic or 360° views, with night vision, thermal and false-colour modes. Tap **Z** to toggle it and press **F9** for settings.

**TAC map.** A new tactical screen with terrain relief, contours, airfield outlines, unit classes and a 5 km scale for low flying.

**Combat assistance.** NAV, A2A, A2G and landing layouts on the helmet display, contact filters, grouped locks, and an engagement card with SHOOT / HOLD / SUPPORT cues. Hold the ARGUS key for the task wheel.

**New airframe and cockpit.** A revised 6th-gen airframe with a refitted cockpit, matte canopy frame, bronze glazing and new exhaust glow.

**New weapons.** The M92 Kestrel (a 92-round Dart II pod that also hits incoming missiles and light vehicles), the Helios family, the Stealth Jammer Pod, and continuous or pulse fire for the HADES laser and Medusa.

**Cockpit radial menu.** Hold **Radial Menu**, then choose **HUNTSMAN / Cockpit** for the visor, layouts, displays and settings. Works on a controller.

## Other additions

- Carrier spawns on p2082's Aethel Class and Aryx's Helion-class carriers
- 72 flares
- Ground startup sequence when you first advance the throttle
- 0.35 physical HUD instruments, a caution strip and FLARE / JAM / TOW status
- Damage page showing the damaged side and the current flight limits
- Fuel advisories, arrival fuel estimate and landing guidance
- Taxi chart with airport map and taxiway route, including short Inverno fields
- Stores page showing each weapon's icon at its station
- Optional automatic flares and jamming (single player only, like every automatic defence)
- Configurable pilot shortcuts and a Hush Alarm option
- Four new loading screens
- Archangel flare rejection restored for 0.35; Stratos and Sea Wraith retuned
- Automatic HADES defence is now off by default

Single-player flight-test build. Not tested in multiplayer; every automatic defence (HADES, DIRCM, ECHO, auto flares and jamming) is switched off in multiplayer. The spoken ARGUS voice pack is not included.
