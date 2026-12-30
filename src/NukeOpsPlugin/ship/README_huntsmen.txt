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
The menu opens on the settings that matter. Tick "Advanced settings" for the rest.
You do not have to change anything: in single player every automatic defence is
on from the start.
- "Automatic defences" (default: All). One switch over the four below. Off: none
  of them. Custom: each as its own switch says; switching one of them off picks
  this for you.
  - Belly laser (HADES): shoots at missiles fired at this aircraft, never at
    other targets.
  - Towed decoy (ECHO): against radar missiles, two per sortie.
  - Flares and jammer: presses the countermeasure button for you.
  - Turrets (DIRCM): against heat-seeking missiles.
- "I like Nuclear Option" (default: off). No assistants, no automation, no visor.
- "Show the ARGUS visor" (default: on). Off only hides it; the defences go on.
- "Allow automation in multiplayer" (default: off). For hosts. Without it the
  automatic defences do not work online.

Keys: fourth mouse button = accept (tap) or task wheel (hold); fifth = full
visor (hold); the key left of 1 = next view; Insert = towed decoy.
The pilot's guide, docs/HUNTSMAN-GUIDE.html in the project repository, explains
the visor and every word on it.
