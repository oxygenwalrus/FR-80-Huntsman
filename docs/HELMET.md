# Helmet display guide

The ARGUS assistant draws on your visor: when to shoot, what is coming and which way to fly. All pictures are from the game, version 0.5.42.

[Back to the readme](../README.md) · [Cockpit guide](COCKPIT.md)

## Attacking

![The helmet display looking at a locked target](img/attack.jpg)

| # | Cue | What it tells you |
|---|---|---|
| 1 | **SHOOT** | In range and lined up. |
| 2 | **Target box** | Your locked target, with its type and range. |
| 3 | **Launch rail** | Ticks for minimum, no-escape and maximum range; the arrow is where the target is now. |
| 4 | **Verdict and weapon** | **SHOOT NO ESCAPE** is the one you want. Otherwise IN RANGE, PULL (with the degrees to turn), MIN RANGE, OUT +km, NO AMMO, or why you cannot engage: NO LOS, TOO LOW, TOO HIGH, TOO FAST. |
| 5 | **Range scale** | The game's MAX, NEZ and MIN scale for the selected missile. |
| 6 | **DL TRACK RADAR SILENT** | The data link is holding the target. You can switch your radar off and still shoot. |

Look straight at the target and more appears beside it: how far off your nose it is against the launch limit, whether the missile can make the turn, its aspect, closing speed and altitude.

## After you shoot

![The helmet display with a missile on its way](img/after_launch.jpg)

| # | Cue | What it tells you |
|---|---|---|
| 1 | **SUPPORT 8s** | Keep the target in your radar for this long. The box turns yellow while you must. When you may leave it reads **COLD OK**. |
| 2 | **Rounds left** | The selected weapon and what remains. |
| 3 | **RADAR 40km** | The enemy radar that matters most, and how far away it is. |

## Defending

![The helmet display with a missile coming in](img/defend.jpg)

| # | Cue | What it tells you |
|---|---|---|
| 1 | **Missile arrow** | Points at a missile you cannot see. The ring empties as it closes (full at 20 s), and the word below says what is beating it, here DECOYED. |
| 2 | **Notch gates** | Fly through them. They lead your nose side-on to the radar that is guiding the missile. |
| 3 | **Game marker** | The game's own radar missile marker, with its range. |
| 4 | **Defence line** | What is working for you: AUTO, the laser, the towed decoy, flares and jammer, and the DIRCM turrets. |

![A DEFEND call](img/defend_cue.jpg)

**1. DEFEND**: this missile needs you to manoeuvre. Other calls name the button or the move instead: POP FLARES, ENGAGE JAMMER, BREAK, ROLL LEFT FOR LASER.

![A missile shot down by the laser](img/defeated.jpg)

| # | Cue | What it tells you |
|---|---|---|
| 1 | **Hades message** | The belly laser has taken a missile on. |
| 2 | **MISSILE DEFEATED** | And what beat it: LASER, DECOY or DIRCM. |

### The laser's "H" mark

A small **H** beside a missile shows what the Hades laser can do about it:

| Mark | Meaning |
|---|---|
| Green H | It can reach the missile. |
| Green H in a box | It is lasing it now. |
| Amber H | In reach, but the charge is low. |
| Amber H struck through | Your own airframe is in the way. Roll to clear it. |

No H means the missile is out of the laser's reach, or the laser is off.

## Turning it down

Under *Quick switches* in the mod settings, **Automatic defences** switches the laser, decoy, flares, jammer and DIRCM together (All, Off or Custom). **I like Nuclear Option** removes our assistants, automation and visor altogether. Online, automatic defences run only if the host allows it.
