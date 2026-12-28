# ARGUS and TALOS audit

Version audited: 0.5.35 (commit `5c50572`). Date: 28 December 2026.

**Status.** All seven faults and the simplification plan are now in the source, and the guide is written (`HUNTSMAN-GUIDE.html`). **None of it has been built against the game or flown.** What to check first is in `../RELEASE-NOTES-NEXT.md`. The text below describes 0.5.35 as it was, so its line numbers no longer match. Where the result differs from the plan:

- `SWP -> MAUL` became `BEST WEAPON: MAUL` (not `BETTER:`), the same words as the wheel. An empty release says `NOTHING CHOSEN`, a refused switch `DID NOT SWITCH - STILL` and the weapon you still have.
- The four defence switches stay visible under the new *Automatic defences* switch instead of behind Advanced, so anyone can switch a single defence off. Doing that changes the one switch to *Custom*.
- Decision 2 is made: every automatic defence is on by default in single player. A radar that tracks you is marked by default too, but only marked: other icons now fade or disappear only when the pilot chooses HIGHLIGHT RADAR.
- One more dead control turned up: every repeating alarm is a spoken one, so the alarm key and HUSH ALARM do nothing until the voice ships. The key is hidden from the settings menu. The radial menu entry remains.

**Scope.** What the pilot sees, presses and is told by ARGUS (the assistant: visor, task wheel, weapon advice) and TALOS (the threat and missile-defence picture), prompted by player feedback. This is the audit and the simplification plan. The player guide comes after the decisions in section 6.

**How it was checked.** By reading the plugin source. The defence planner (`ArgusLadderRules.cs`, `ArgusAutoCmRules.cs`) was also compiled and run against simulated missiles. The full plugin was **not** built or flown: it needs the game's own files, and the aircraft bundle is not in this repository. Each finding says how sure it is:

- **Proven**: the code was run and showed it.
- **Read**: it follows directly from the code.
- **Likely**: the best explanation, but it depends on game behaviour or on what the player did.

**Terms.** ARH (active radar homing: a missile with its own radar), SARH (semi-active radar homing: it needs the launcher's radar), IR (infrared: heat seeking), DIRCM (directional infrared countermeasures: turrets that dazzle heat seekers), HADES (the belly laser), ECHO (the towed radar decoy), SAM (surface-to-air missile), HUD (head-up display).

---

## 1. Verdict

The decision-making underneath is good. The planner sorts up to eight missiles, budgets the laser's charge, holds a missile for the laser instead of fighting it, and picks one manoeuvre at a time. It does not need simplifying.

**The reporting is the problem.** The jet makes sound decisions and then doesn't say which one it made, whether it worked, or whether a word on the glass means "I am doing this" or "you do this". It is like a co-pilot who flies well but only mumbles. Players read that as complexity. Most of it is missing or contradictory feedback.

Three things made it worse:

1. **The voice was removed and nothing replaced it.** Several facts were only ever spoken, including "Laser kill".
2. **One feature has several names, and several switches do nearly the same job.**
3. **The README documents 7 of about 90 settings** and none of the control keys.

The players did nothing wrong. All three of their questions trace back to the mod.

---

## 2. Answers to the players

### "Was it the belly laser that got the ARH off us?"

They could not have known, because the mod never says. The visor shows `MISSILE DEFEATED` with no cause (`ArgusHmd.cs:467`).

"Auto-defence" is really four separate systems with four switches:

| System | Setting | Default | Works against | Can it explain a beaten ARH? |
|---|---|---|---|---|
| HADES laser | Automatic missile defence | **off** | any missile aimed at you, inside its range and arc | Yes, if switched on |
| Flares and radar jammer | Auto flares and jammer | **off** | flares: IR; jammer: ARH and SARH | Yes (jammer), if switched on |
| ECHO towed decoy | Automatic towed decoy | **on** | ARH and SARH | Yes. It deploys itself, even if you never press Insert |
| DIRCM turrets | Automatic DIRCM | **on** | IR only | **Never** |

So there are four candidates: the laser, the jammer, the decoy, or their own flying. If they also had the decoy out, the decoy is a strong suspect, but only the log can settle it.

What they can look for today:

- **Laser**: `HADES ENGAGING` with a countdown, a ticking sound, and a line in the game's own action report when it starts firing.
- **Decoy**: `ECHO CAPTURED`, and `ECHO CAP` beside the missile.
- **Afterwards**: `BepInEx/LogOutput.log`. Look for `Hades: automatic missile defence on`, `ECHO captured`, `ECHO deployed`, `ARGUS defence result: … beaten`. There is no line for a laser kill (issue 3).

The laser also stands down silently in a common situation: **if the laser is the selected weapon and anything is locked, automatic defence stops**, because the mod assumes the pilot wants the laser (`HadesDefence.cs:400-401`). That one is not even logged.

### "Best weapon named the right missile but didn't switch to it"

Mostly the mod's fault. Two things display a weapon name without selecting it, and nothing on screen says so:

1. **On the wheel, highlighting BEST WEAPON only previews the name.** The switch happens when you *release the button* while still pointing at it. If a thumbstick springs back to centre first, the choice is dropped with no message. The allowance is 0.6 seconds on the hold-wheel and only **0.06 seconds** in the radial menu (`ArgusWheel.cs:226-240`).
2. **The `SWP -> MAUL` text is advice**, but it reads as something that has just happened (`ArgusTactical.cs:576-578`, `651`).

Two rarer cases show `SELECTED` although nothing visibly changes: the pick is the same missile on another station, or the game refused the switch. The mod never checks (`ArgusWheel.cs:597-612`).

**What to tell them:** lock the target, hold the ARGUS button (4th mouse button by default), point at BEST WEAPON, and release *the button* before letting go of the stick. Then check the `SEL` line under the locked target.

### "Some kind of focus/priority thing we don't get"

The name is misleading. FOCUS THREAT doesn't prioritise a target. It does not lock, choose a weapon, or steer the defences. It is a highlighter: it brackets one enemy **radar** and quiets the rest: ground and friendly icons fade to 15 %, and on the game's new 0.35 head-up display they disappear completely. It works on radars only, and its confirmation, `FOCUS ON`, doesn't say what it picked.

### "The target selection HUD"

Probably the lock card: corner brackets, a range bar, the `SEL` weapon line, and a verdict such as `SHOOT` or `HOLD - MASKED`. It is not explained anywhere. **This needs confirming with the players** (section 6).

---

## 3. Faults to fix

These are defects, not matters of taste. Most serious first.

### Issue 1. The visor never says FLARE or JAM to a pilot who defends by hand

**Proven.** With *Auto flares and jammer* off, which is the default, the on-screen missile marker never shows FLARE or JAM. Simulated result with a working jammer or flares fitted:

| Seconds to impact | Radar missile shows | Should show | Heat missile shows | Should show |
|---|---|---|---|---|
| 10 | MOVE | **JAM** | MOVE | MOVE |
| 6 | MOVE | **JAM** | MOVE | **FLARE** |
| 3.5 | BREAK | BREAK | BREAK | BREAK |

"Should show" follows the mod's own older timing rule (`ArgusGuides.MissileCue`), which is still in the code, until the planner's BREAK takes over. The one exception is the turn marker for radar missiles, which works separately and can still say `JAM NOW`.

**Cause.** `ArgusAutoCm.Available()` returns an empty kit when the *automation* is off (`ArgusAutoCm.cs:85-90`). The planner takes that to mean the jet *has* no flares or jammer, so it never advises them, and the visor accepts that answer (`ArgusHmdAssist.cs:128-144`). "Not allowed to press the button" and "doesn't have the button" are treated as the same thing.

**Effect.** The pilots who most need the prompt don't get it on the missile itself. Off screen, the edge arrow can show `MOVE` and `JAM` together for the same missile, because it uses both rules (`ArgusHmd.cs:579`, `644`).

**Fix, and a trap.** Don't simply report the real kit to the planner. The planner would assume flares were being used, wrongly mark them as "not working", and push the laser to a different missile. Fix the display instead: when automation is off and the planner has nothing working on the missile, fall back to `MissileCue`. Keep "what you should press" and "what the jet will press" as separate values.

### Issue 2. The cockpit HADES light is always green

**Read.** On the left cheek panel, green means active. The HADES light turns green whenever the laser defence component exists on the aircraft (`HuntsmenScreens.cs:1183`), and it exists whether the setting is on or off (`HadesDefence.cs:346-348`). So it glows green with automatic defence **off**, and with no laser loaded.

A player who looks down to check whether the laser is armed gets the wrong answer. The HADES chip on the combat screen uses the real state and is correct.

**Fix.** Drive the light from the same state as the chip: dark = off, green = ready, amber = firing or can't fire.

### Issue 3. Nobody is told what beat the missile

**Read.** The mod *does* detect a laser kill, but only so the voice can say "Laser kill". The voice isn't shipped, so the detection is skipped along with the sound (`ArgusHadesCalls.cs:37`, `ArgusOptions.cs:99`). No text or log line replaces it. DIRCM and ECHO have no word at all in the missile marker (`ArgusHmdAssist.cs:13-29`).

**Fix.** Say the cause: `DEFEATED - LASER`, `- DECOY`, `- JAMMER`, `- FLARES`, `- DIRCM`, or plain `MISSILE DEFEATED` when it isn't certain. The laser and decoy can be stated with confidence. Jammer and flares can only be "was running at the time", so don't claim more than that. Write the same line to the log.

### Issue 4. VISOR LEVEL: STANDBY quietly switches off defences

**Read.** STANDBY sounds like a display setting. It also stops the automatic DIRCM, decoy, flares and jammer, because the planner doesn't run (`ArgusTactical.cs:288-292`, `372`; `ArgusAutoCm.cs:101`). HADES alone keeps working. The only message is `VISOR STANDBY`.

A player who hides the visor because it is cluttered loses their missile defence without being told. This is the most dangerous interaction in the audit, because clutter is exactly what these players complained about.

**Fix.** Hiding the visor must only hide the visor.

### Issue 5. Best weapon can fail silently or claim success wrongly

**Read** for the behaviour, **Likely** as the cause of the players' report.

- Releasing with nothing selected closes the wheel without a word.
- The tap shortcut does nothing, silently, during a missile fight, with the overlay off, or if the offer changed during the press (`ArgusWheel.cs:166-176`).
- Success is announced without checking that the weapon changed.
- A suggestion only appears if the current weapon can't hit that kind of target *at all*. A poor choice gets no suggestion (`ArgusTactical.cs:573-574`).
- The visor suggestion is hidden by default (*Adaptive visor*), leaving only a small line on a cockpit screen (`ArgusHmd.cs:403`).

**Fix.** Keep the last highlighted item for about 0.5 seconds after the stick centres, in both menus. Say `CANCELLED` when nothing was chosen. Report `SELECTED` only once the selected station has actually changed, otherwise `CAN'T SELECT`. Treat the same missile on another station as already selected. Change `SWP -> MAUL` to `BETTER: MAUL`.

### Issue 6. HADES never tells the pilot why it isn't firing

**Read.** Gear not locked, too low and recovering from a pulse are written to the log only (`HadesDefence.cs:572-585`). "The pilot has the laser" is not written anywhere. The visor covers only masked, saturated and low charge.

**Fix.** One reason, shown only while a missile is inbound: `LASER OFF - GEAR`, `LASER OFF - YOU HAVE IT`, `LASER OFF - CHARGING`.

### Issue 7. The README sends players to the wrong place

**Read.** It says the laser switch is in the section "Hades Missiles Defence". That is true in the config file, but the F1 menu regroups it under "3. Automation" (`MenuLayout.cs`). The settings tables leave out the other three defence switches, and the release notes say "hold the ARGUS key" without naming it.

---

## 4. Where the complexity comes from

### Too many names

| What it is | What it is called |
|---|---|
| Highlight one enemy radar | Focus Threat, Auto Threat Isolation, Threat Isolation Focus Key, EMITTER ISOLATED, Reticle Emitter Priority |
| Show only air or only ground contacts | HMD FILTER (wheel), HUD FILTER (radial menu), LAYOUT (radial menu and the ` key) |

The filter and the layout are the same control: the filter just sets the layout (`TalosIsolation.cs:218-226`). It also has a side effect nobody is warned about: the air layout **hides ground units completely**.

### Too many ways to clear the screen

Eight overlapping controls: Enabled, Mode (Full / Combat / Standby), HMD Overlay, Adaptive visor, Expanded Visor Key, Declutter in a missile fight, the layout filter, and individual cue switches. Full and Combat are nearly identical by default, because Adaptive visor already hides most of what separates them.

### Words that mean two things

- **HOLD** means "keep flying this way" (`HADES HAS IT - HOLD`) and "don't shoot" (`HOLD - MASKED`). In a fight those are opposite kinds of instruction.
- **FLARE, JAM, HADES** don't say who acts. With automation on, `JAM` means the jet is jamming. With it off, it should mean *you* must jam.

The visor has roughly 60 different words and phrases. That is a vocabulary test in the middle of a dogfight.

### Too many ways in

- At least 8 default keys and mouse buttons, plus 13 unassigned actions in the game's controls menu.
- A hold-wheel with 6 tasks, and a radial menu with 3 pages and 22 entries that repeats the same 6 tasks. Several actions can be reached three or four ways.
- About 90 settings. Eight "Copilot" settings do **nothing** in this release, because they only shape speech that isn't shipped: Personality, Contextual dialogue, Flight milestones, Degraded data calls, Copilot subtitles, Ambient commentary, Extra repetition suppression, Dynamic urgency.

---

## 5. Simplification plan

**Principle:** the pilot should always be able to answer three questions at a glance. *What should I do? What is the jet doing for me? Did it work?* Anything on the visor that answers none of them is a candidate for removal.

### Step 1. Make it honest (issues 1 to 7)

Fault fixes with no redesign. Do these whatever else you decide. They answer all three player questions, and a guide written before them would have to document bugs.

### Step 2. One defence status line

A single line that is always in the same place:

```
AUTO DEFENCE   LASER READY   DECOY 2   JAMMER OFF   DIRCM READY
```

- **Green** = will act by itself. **Grey** = off, you do it. **Amber** = on but can't act, with the reason.
- During an attack, the system that is working lights up. Afterwards the line says which one won.
- Show it for a few seconds after spawning, so players learn on the ground what is on.

This one change removes most of the "we have no way to tell" problem.

### Step 3. Separate your orders from the jet's actions

| Now | Proposed |
|---|---|
| `JAM` (either meaning) | `PRESS JAMMER` for you, `JAMMING` for the jet |
| `FLARE` (either meaning) | `PRESS FLARES` / `FLARING` |
| `HADES HAS IT - HOLD` | `LASER HAS IT - FLY STRAIGHT` |
| `OUTRUNNING IT 8s - HOLD` | `OUTRUNNING IT - KEEP GOING 8s` |
| `HOLD - MASKED` | `DON'T FIRE - BLOCKED` |
| `HADES MASKED - ROLL L` | `ROLL LEFT FOR LASER` |
| `SWP -> MAUL` | `BETTER: MAUL` |

After this, HOLD disappears and every order starts with a verb.

### Step 4. Merge the duplicates

| Now | Proposed |
|---|---|
| Visor level Full / Combat / Standby, plus HMD Overlay | One switch: **Visor on / off**. Never touches the defences |
| HMD filter, HUD filter, Layout | One control: **View: ALL / AIR / GROUND** |
| Focus, isolation, emitter priority | One name: **Highlight radar**, and the message names the target: `HIGHLIGHT: ` and the unit's name |
| Hold-wheel and radial menu repeating 6 tasks | Wheel for combat, radial menu for displays and setup |
| Four defence switches | One **Automatic defences** switch, with the four behind Advanced |

Wheel after the merge, with five entries: **Best weapon, Lock threat, Highlight radar, View, Clear locks**.

### Step 5. Cut the settings list

- Hide the eight settings that do nothing until the voice ships.
- Show about a dozen in F1 and mark the rest Advanced. The menu grouping code (`MenuLayout.cs`) already controls how entries appear, so this should be a small change. Check that the configuration manager's "advanced" flag works through the same route.
- Saved names in the config file stay the same, so nobody loses their settings.

### What not to cut

- **The planner.** It is the best part of the mod.
- **The steering gates.** They show a course instead of describing one, which is what the text should be doing too.
- **The expert settings.** Hide them, don't delete them.

### Costs

- Renaming breaks habits and any existing videos. Better now, in a pre-release, than after a full release.
- A single defence switch hides a real choice: some pilots want the decoy but not the laser. That is why the four switches should stay under Advanced.
- Every wording change has to fit the visor, so it needs a check in the game.

---

## 6. Decisions and questions

**Decisions for the mod author**

1. **Fix first or guide first?** Recommended: steps 1 to 4, then the guide. Otherwise the guide teaches names that are about to change.
2. **Default for automatic defences in single player.** Today two are on and two are off, which nobody would guess. Recommended: all on, with the status line making it visible. This would reverse your own choice in 0.5.24, which turned automatic HADES off by default. The release notes don't say why, so if there was a balance reason, "all off" is the next best answer. The mix is the worst one. Online stays controlled by the host either way.
3. **Is "Highlight radar" worth keeping on the wheel,** or should it be automatic only?

**Questions for the players**

1. Which on-screen element do they mean by "target selection HUD"? A screenshot would settle it.
2. For best weapon: stick or mouse, and the hold-wheel, a tap, or the radial menu?
3. Which of the four defence switches were on, and can they send `BepInEx/LogOutput.log` from that flight?

**Settling the laser question with a test.** Single player, one ARH launcher, one system switched on at a time:

| Run | Laser | Jammer | Decoy | Shows |
|---|---|---|---|---|
| 1 | off | off | off | whether flying alone beats it |
| 2 | **on** | off | off | whether the laser does |
| 3 | off | **on** | off | whether the jammer does |
| 4 | off | off | **on** | whether the decoy does |

Fly the same course each time, with the gear up and **a weapon other than the laser selected**. Repeat each run a few times, since one missile proves little.

---

## 7. Work list

| # | Item | Kind | Size | Depends on |
|---|---|---|---|---|
| 1 | FLARE / JAM prompts when automation is off | Fault | Small | |
| 2 | HADES cheek light shows the real state | Fault | Small | |
| 3 | Name the system that beat the missile, on screen and in the log | Fault | Medium | |
| 4 | Visor off no longer disables defences | Fault | Medium | |
| 5 | Best weapon: tolerant release, cancel message, checked result | Fault | Small | |
| 6 | Show why the laser is holding off | Fault | Small | |
| 7 | README: F1 section names, all four switches, keys | Docs | Small | |
| 8 | Defence status line | Redesign | Medium | 3, 6 |
| 9 | Orders versus actions wording, remove HOLD | Redesign | Medium | 1 |
| 10 | Merge visor level, filter/layout and focus | Redesign | Medium | 4, decision 3 |
| 11 | One Automatic defences switch | Redesign | Medium | 8, decision 2 |
| 12 | Cut and hide settings | Redesign | Small | |
| 13 | Player guide | Docs | Medium | 1 to 11 |

Items 1 to 6 change behaviour in flight or what the cockpit shows, so each needs a check in the game before release.
