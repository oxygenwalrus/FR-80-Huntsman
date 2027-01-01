# FR-80 Huntsman 0.5.57

For Nuclear Option 0.35 with the update of 21 December 2026 · BepInEx 5 · Blueprinter 2.2.0. Replaces 0.5.42; the list below is everything new since then.

**Install:** download **one** of the files and unpack both files (the DLL and its `meta.json`) into `BepInEx/plugins/com.nikkorap.blueprinter/addons/nukeops.huntsmen/`. Delete the old Huntsman DLL there first.

| Download | What it is |
|---|---|
| `NukeOps_Huntsmen.zip` | 0.5.57, the standard Huntsman: no vertical tails |
| `NukeOps_Huntsmen_0.5.57.dll` | the DLL of the standard Huntsman on its own, the same file as in the zip |
| `NukeOps_Huntsmen_with_fins.zip` | 0.5.58, the same release with the folding tail fins kept |

In multiplayer everyone should use the same file.

## New

- **Far more loadout choices.** The forward bays, rear bays and wing stations are picked independently, with more weapons and rack sizes. **A saved mission that used a removed rack may need its loadout picked again.**
- **Host limits for multiplayer** (settings section "Huntsman multiplayer host"): a cap per aircraft on air-to-air missiles, Stratos, Sea Wraith, Jester and Helios, and switches for Huntsman weapons, Aryx weapons, wing pylons and nuclear stores. Everything is unlimited and allowed by default. Racks over a limit are removed at spawn.
- **Passive sensing:** a radar warning from an aircraft puts it on your team's map, and the optical sensors see moving targets further. Both can be switched off.
- **Cut the towed decoy** by pressing the countermeasure button again with TOW selected.

## Changed

- **Take-off:** the nose lifts earlier instead of sticking to the runway.
- **Helmet:** the game's own helmet symbols and start-up animation are back.
- **Helios-N** is offered only where the mission allows event content.
- Lighter on your PC.

## Fixed

- **Sea Wraith** attack on land targets.
- **Kestrel pod:** long missiles no longer show out of the bay and through shut doors.
- Some players could not join a faction on a dedicated server once a Dart II had been fired.
- Weapon descriptions in the encyclopedia showed another weapon's text.
- Canopy glass.

## Known

- The new loadout choices have been checked by tests, but **weapons have not been released from the new racks** in the game, and the loadout menu has not been tried by hand.
- The launch verdict over the range scale and the hard-to-read "FUEL --:-" readout, both reported before, have not been re-checked.
- The with-fins download has passed the build checks but has not been started in the game.

Flight-test build. Checked by scripted tests, single player. Not flown by hand and not tested by two players online. Reports are very welcome.
