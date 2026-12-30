# Cockpit guide

What each screen in the Huntsman is telling you. All pictures are from the game, version 0.5.42.

[Back to the readme](../README.md) · [Helmet display guide](HELMET.md)

## The panel

![The Huntsman cockpit panel with numbered parts](img/cockpit.jpg)

| # | Part | What it tells you |
|---|---|---|
| 1 | **MSL / LOCK lamps** | MSL: a missile is coming, with its seeker type. LOCK: a radar has you. It reads SPK when a radar is only tracking you. |
| 2 | **Missile and radar lines** | How many missiles are inbound, how far and how soon. Below, the radar that matters most: name, bearing, what it is doing. |
| 3 | **Flares, IR, RCS** | Flares left, how hot you look, and how big you look on radar. Open bays and outside stores make you bigger. |
| 4 | **Status box** | The top fault or caution, such as a damaged part, low fuel or a return-to-base call. |
| 5 | **WPN / BAYS / HOOK** | Weapons armed or safe, bay doors, tail hook. |
| 6 | **Damage page** | Your aircraft with hurt parts lit, and the G and angle-of-attack limits you have left. The Hades laser's state is at the bottom. |
| 7 | **Flight display** | Mach, G, angle of attack, heading, speed and altitude tapes, and the selected weapons. A target lock swaps it for the [lock-on screen](#lock-on-screen). |
| 8 | **Radar map** | The [tactical map](#radar-map). The target camera covers it while you have a lock. |
| 9 | **Stores and engines** | Rounds on every station, the selected weapon, and RPM and thrust for each engine. |
| 10 | **Fuel page** | Tank levels, time and range left, bingo fuel, weight and thrust-to-weight. |
| 11 | **Warning tiles** | Left engine, right engine, fuel and Hades at a glance. |

## Radar map

Heading up: your aircraft stays nose up and the world turns under it.

![The radar map with numbered parts](img/radar.jpg)

| # | Part | What it tells you |
|---|---|---|
| 1 | **Threat list** | Worst first: name, bearing and state. SRCH is looking, TRK sees you, GUIDE is guiding a missile, LNCH has launched, MEM is an old contact. `\` changes the filter. |
| 2 | **Range** | What the outer ring stands for. `[` and `]` step it: 5, 15, 30, 50 km or your full radar range. |
| 3 | **NOTCH banner** | The two headings that put you side-on to whatever is guiding on you. |
| 4 | **Radar cone** | Where your own radar is looking. |
| 5 | **Radar threat** | A radar that is on you, with a line to it. T1, T2, T3 ranks the three to deal with first. |
| 6 | **Notch line** | Fly along the amber arrows to beam the threat. |
| 7 | **You** | Always in the middle. |
| 8 | **Enemy and missile** | Enemies are red, with their type. The pink arrow is an incoming missile, pointing the way it flies. |
| 9 | **Friendlies** | Blue. |
| 10 | **Hades reach** | The blue wedge: how far the laser turret reaches. |
| 11 | **Alert lamps** | Air, ground or sea radar on you, missile inbound, jammed. |
| 12 | **Signature (SIG)** | How much further radars see you than when you are clean, and why (bays open, outside stores, afterburner). |

The custom map is on by default. **Custom radar screen** under *Cockpit Screens* in the mod settings gives you the game's own radar screen back.

## Lock-on screen

Lock a target and the flight display becomes this.

![The lock-on screen with numbered parts](img/lockon.jpg)

| # | Part | What it tells you |
|---|---|---|
| 1 | **Target** | AA (air) or AG (ground), and what you have locked. |
| 2 | **Fire cue** | SHOOT: in the no-escape zone and lined up. IN RNG: in range. HOLD or OUT: out of range. |
| 3 | **Target data** | Range, altitude, Mach, aspect (coming at you, side on or running away) and closing speed. |
| 4 | **Scope range** | Zooms to fit the target. |
| 5 | **Your target** | The red bracket, with a line from you. Extra locks are numbered. |
| 6 | **Radar threat** | A radar that is on you. |
| 7 | **Unknown contact** | Amber square. |
| 8 | **Launch ladder** | Top tick is maximum range, the solid bar is the no-escape zone, the arrow is the target. |
| 9 | **Target range** | In kilometres. |
| 10 | **Warning ring** | Threats from any side are plotted around you. |
| 11 | **Your missile** | Weapon, seconds to impact and phase: DL still needs your radar, SRCH is searching, ACT is on its own. Below it, what to do: CRANK, SUPPORT or COLD OK. |
| 12 | **Chips** | Number of threats, the Hades laser's state and which locked target this is. |
