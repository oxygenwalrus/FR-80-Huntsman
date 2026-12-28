# FR-80 Huntsman, next version (not released)

Changes in the source since 0.5.35. **Not built against the game yet and not flown.**

## Changed

- **Every automatic defence is on by default in single player:** belly laser, towed decoy, flares and jammer, DIRCM turrets. This also reaches players who update, because the old defaults saved in their settings file are no longer read. **If you had switched the decoy or the turrets off, switch them off once more.** Online nothing changes: the host still has to allow automation.
- **A radar that tracks you is marked by itself.** It is only marked. Fading or hiding other markers now happens only when you choose HIGHLIGHT RADAR.
- **The visor tells you which button to press.** With automatic countermeasures off, or online where they are not allowed, it now says PRESS FLARES or PRESS JAMMER beside the missile, or SELECT FLARES when the button is set to something else. Before, it never did.
- **It says what beat a missile:** MISSILE DEFEATED - LASER, DECOY or DIRCM. Where nobody can be sure, it only says what was running. The log has the same line for every missile.
- **A status line for all automatic defences:** which of them will act by themselves, which are yours, and why one cannot act now (LASER NEEDS GEAR UP, LASER CHARGING). Shown for ten seconds when you take the aircraft, when you change a switch, and during an attack.
- **One switch, Automatic defences,** over the laser, towed decoy, flares and jammer, and DIRCM turrets: Off, Custom or All. All is the default. Switch one defence off and it changes to Custom. It is also in the radial menu.
- **Plain words.** An order starts with a verb (ROLL LEFT FOR LASER). What the jet does by itself does not (LASER FIRING). HOLD is gone from the visor, because it meant both "keep going" and "don't shoot".
- **One View control** (all, air only, ground only, landing) replaces HMD FILTER, HUD FILTER and LAYOUT. FOCUS THREAT is now HIGHLIGHT RADAR and names the radar. The wheel has five tasks instead of six.
- **A shorter settings menu.** Everything else is behind Advanced settings. Saved settings are kept, except three defaults that are now on: belly laser, flares and jammer, radar highlight.
- **A pilot's guide:** `docs/HUNTSMAN-GUIDE.html`.

## Fixed

- Hiding the visor (Standby) also switched off the automatic decoy, DIRCM, flares and jammer. It now only hides the visor.
- Best weapon could say SELECTED when nothing had changed. It now waits until the game has switched, and says so if it did not.
- A stick that springs back to the middle no longer cancels the choice in the radial menu. Letting go with nothing chosen gives an answer.
- The HADES light in the cockpit was always green. It now shows whether the laser would fire by itself.

## To check in the game before release

| # | Do this | Expect |
|---|---|---|
| 1 | Start with a settings file from 0.5.35, take off | F1 shows All and four ticks (three or fewer if you had unticked the decoy or turrets). The status line for ten seconds, on one line, not over other text, nothing marked OFF |
| 2 | Automatic defences Off, radar missile, jammer fitted | EVADE, then PRESS JAMMER at about 10 s, then BREAK. While you press: JAMMING |
| 3 | The same with a heat missile | PRESS FLARES at about 6 s |
| 4 | Set the countermeasure button to the other type | SELECT FLARES or SELECT JAMMER |
| 5 | Untick all but the laser. Radar missile, gear up, another weapon selected | Automatic defences changes to Custom. LASER FIRING, then MISSILE DEFEATED - LASER, and the same in the log |
| 6 | The same with only the towed decoy ticked | DECOY HAS IT, then MISSILE DEFEATED - DECOY |
| 7 | Hide the visor, then have a radar missile fired at you | The decoy still comes out |
| 8 | Best weapon with a stick, a mouse and from the radial menu | The weapon changes, then SELECTED and its name |
| 9 | Gear down, normal settings | HADES light dark. Status line: LASER NEEDS GEAR UP |
| 10 | View ALL with the game's own A/A button pressed | Ground units stay visible |
| 11 | F1 menu | Short list first. Advanced settings shows the rest. The new names appear |
| 12 | Join a host with automation off | AUTO DEFENCES OFF ONLINE. Nothing acts by itself |
| 13 | Normal settings, several missiles of both kinds at once | Laser, decoy, flares, jammer and turrets share them out. Watch the laser's charge: the jammer uses the same power |
| 14 | Let a SAM radar track you, then choose HIGHLIGHT RADAR twice | First RADAR beside it and no other marker gone. Then the others fade. Then back to normal |
