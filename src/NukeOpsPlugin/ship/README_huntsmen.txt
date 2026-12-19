Nuke Ops: FR-80 Huntsman  (version {VERSION}, built for Nuclear Option {GAME_VERSION})
========================================================================

A single-seat sixth-generation stealth fighter for Nuclear Option, added through
the Blueprinter modding framework. Free and open source; code under MIT, art and
source materials under CC BY 4.0 (see LICENSE and LICENSE-ASSETS in the project
repository, which also lists third-party terms).

Install
-------
1. Install BepInEx and the Blueprinter plugin (com.nikkorap.blueprinter) for
   Nuclear Option, as its own instructions say.
2. Copy this folder (NukeOps_Huntsmen, holding NukeOps_Huntsmen_{VERSION}.dll
   and meta.json) into
     <Nuclear Option>\BepInEx\plugins\com.nikkorap.blueprinter\addons\
   The aircraft is inside the DLL: install the DLL only, never a loose .nobp next
   to it (the aircraft would register twice).
3. Start the game. The FR-80 Huntsman appears in the hangar and aircraft list.
To remove it, delete the NukeOps_Huntsmen folder.

What it adds
------------
- The FR-80 Huntsman, one seat, with its own cockpit and tactical screens.
- Internal weapon bays and hardpoints. If the Aryx Weapon Pack is installed, its
  stores are offered as extra bay options (only then; nothing of that pack is
  included here).
- Folding tail fins, a tail hook with its cover door, landing gear, and bay doors
  that wait for the gear.
- A belly laser turret.
- Liveries: Factory Grey, BDF Ghost Grey, BDF Navy Digital, BDF Splinter, PALA
  Black and Silver, PALA Checkmate, PALA Digital Desert, PALA Serdyukov Blue.

Settings (press F1 in game with the BepInEx Configuration Manager installed, or
edit BepInEx\config\nukeops.huntsmen.cfg after the first start)
-----------------------------------------------------------------------------
Safety warnings start on. Extras start off: switch on what you want.
Section "Cockpit Screens":
- "Startup checks" (default: off). The cockpit startup checks when you take the
  aircraft on the ground. Applies from your next aircraft.
Sections "A.R.G.U.S. ..." (combat assistant):
- Off by default: shoot cue and target card; laser, notch and landing guides;
  own missile status; auto threat isolation; unit outlines; flight, shoot,
  contact, weapon, reply and advisory voice calls; replacing the game's stall
  and overspeed sounds. Auto flares and jammer and SAM range domes stay off.

Section "Hades Missiles Defence":
- "Automatic missile defence" (default: off). The belly laser automatically
  engages missiles fired at this aircraft (missiles only, never other targets).
  Single player only: it never works in a multiplayer session. Manual use of the
  laser is unchanged. Takes effect at once.
