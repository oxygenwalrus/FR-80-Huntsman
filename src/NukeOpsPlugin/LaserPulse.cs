#if NXF_HADES
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NukeOps.NX
{
    // Pulse mode of the Huntsmen's lasers (the director, 2026-12-13: "fewer shots and higher drain but more initial damage ... where the medusa one can do some damage but sets
    // things on fire more readily"; 2026-12-14: "a second hidden loadout option so when you add the laser you really add two in, one normal one pulse").
    // The laser mount carries two Laser weapons (the builder, NukeOpsLaser.cs AddPulseLaser): the steady one, and one whose WeaponInfo is <mount>_pulse_info. The game makes a weapon
    // station per WeaponInfo, so cycling weapons offers both. Only the second one pulses; the first is the game's own beam, which is also what the missile defence fires.
    // Only on an aircraft whose bundle carries the builder's marker NXPULSE/<mount>.<key>=<value> (Data/nx_laser_<airframe>.json `pulse`); no number is typed here.
    //   which shot   = the pulse laser is always a PULSE (held trigger = a stream of pulses); the other laser is never touched. The pulse laser is the first of the two.
    //   one pulse    = the game's own Laser aims for burst_s with its damage ticks and power draw held off and its beam never shown; the shot is one short heavy bolt
    //                  (director 2026-12-15: "like laser bullets", not a beam). It takes exactly energyKJ off the capacitor at once, and hits like a round of the game's own
    //                  cannons (director 2026-12-17: "almost like a one of the other aircrafts ballistics guns ... blowing off parts"): DamageEffects.ArmorPenetrate with
    //                  pierce / blast (armour, penetration through further parts, blast damage around the hit), the cannon's impact effect and shot sound, and the fire.
    //                  A part that is shot off or wrecked is left alone: the next pulse aims at another part of the same target.
    //   then         = no new pulse for cooldownS; the automatic defence stays off for recoveryS.
    //   fire         = burnPerS damage once a second for burnS on the struck part, with the game's own small flame (fire_small, no damage of its own) drawn on it.
    // Network: nothing new is sent. The owner's machine refuses the trigger while recharging or short of charge (WeaponStation.Fire), so other machines only see firing while a pulse
    // runs; every machine then works out the same pulse from the same firing state (with Slack s of leeway where the aircraft is not simulated), and damage is the server's as always.
    static class LaserPulse
    {
        internal const string MarkerName = "NXPULSE";
        const float Slack = 0.5f;                       // network jitter: a machine that only shows the aircraft accepts a pulse this much before its own count says ready
        const string FlameName = "fire_small";

        sealed class Config
        {
            public string report;
            public float energy, pierce, blast, cooldown, recovery, burnPerS, burnS, burst, beamScale;
        }

        sealed class State
        {
            public Aircraft aircraft;
            public Config cfg;
            public float burstUntil = -100f, readyAt = -100f, recoverUntil = -100f, baseScale = -1f, toldAt = -100f, askedAt = -100f;
            public float shotAt = -100f;
            public bool vehicular;
            public Unit aimedAt; public Transform aimPart; public int turn; public bool deep; public float aimedLast = -100f;       // the piece of the target the pulses go for
        }

        static readonly ConditionalWeakTable<Laser, State> States = new ConditionalWeakTable<Laser, State>();
        static readonly ConditionalWeakTable<Aircraft, State> Fitted = new ConditionalWeakTable<Aircraft, State>();   // the aircraft's pulse laser
        static AccessTools.FieldRef<Laser, bool> fireRef, vehicularRef;
        static AccessTools.FieldRef<Laser, float> tickRef, scaleRef, fireTimeRef;
        static AccessTools.FieldRef<Laser, Renderer> beamRef;
        static AccessTools.FieldRef<Laser, AnimationCurve> curveRef;
        static AccessTools.FieldRef<Laser, Transform> dirRef, partRef;
        static AccessTools.FieldRef<Laser, Unit> targetRef;
        static AccessTools.FieldRef<Laser, AudioClip> soundRef;
        static AccessTools.FieldRef<Laser, AudioSource[]> sourcesRef;
        const float Through = 3f;                        // the line runs this far past the aim point: a part's own pivot can lie on or just short of its surface
        const float BoltLength = 40f, BoltSpeed = 2600f, BoltRange = 6000f;
        const float ShellSpeed = 1100f;                  // the speed a pulse penetrates with (the game's cannons): it traces 110 m past the struck surface
        const float BlastClear = 25f;                    // no blast closer than this to the muzzle: it would reach the own aircraft
        const float AirBlastClear = 60f;                 // the same for the larger blast on aircraft: 5 kg throws fragments 34 m, and the muzzle is under the nose
        const float HitFire = 0.6f;                      // the flash and lick of flame where a pulse lands
        static GameObject flame;
        static bool broken, flameMissing, gunSearched;
        static GameObject hitArmor, hitGround;           // the impact effects and the shot sound of the game's heavy cannon, borrowed from its loaded prefab
        static AudioClip boom;

        internal static void Apply(Harmony harmony)
        {
            try
            {
                fireRef = AccessTools.FieldRefAccess<Laser, bool>("fireCommanded");
                vehicularRef = AccessTools.FieldRefAccess<Laser, bool>("vehicularPowerSupply");
                tickRef = AccessTools.FieldRefAccess<Laser, float>("lastDamageTick");
                scaleRef = AccessTools.FieldRefAccess<Laser, float>("beamScale");
                fireTimeRef = AccessTools.FieldRefAccess<Laser, float>("fireTime");
                beamRef = AccessTools.FieldRefAccess<Laser, Renderer>("beamRenderer");
                curveRef = AccessTools.FieldRefAccess<Laser, AnimationCurve>("damageAtRange");
                dirRef = AccessTools.FieldRefAccess<Laser, Transform>("directionTransform");
                partRef = AccessTools.FieldRefAccess<Laser, Transform>("currentTargetTransform");
                targetRef = AccessTools.FieldRefAccess<Laser, Unit>("currentTarget");
                soundRef = AccessTools.FieldRefAccess<Laser, AudioClip>("fireStart");
                sourcesRef = AccessTools.FieldRefAccess<Laser, AudioSource[]>("sources");
                var update = AccessTools.Method(typeof(Laser), "FixedUpdate");
                var fire = AccessTools.Method(typeof(WeaponStation), "Fire", new[] { typeof(Unit), typeof(Unit) });
                if (update == null || fire == null) throw new MissingMethodException("Laser.FixedUpdate / WeaponStation.Fire");
                // Low: after the turret's beam limit and self-hit lockout (LaserTurret.BeforeBeam), so a held beam uses up no pulse
                harmony.Patch(update, prefix: new HarmonyMethod(typeof(LaserPulse), nameof(Before)) { priority = Priority.Low },
                              postfix: new HarmonyMethod(typeof(LaserPulse), nameof(After)));
                harmony.Patch(AccessTools.Method(typeof(Pilot), nameof(Pilot.TakeDamage)), prefix: new HarmonyMethod(typeof(LaserPulse), nameof(PilotHit)));
                harmony.Patch(fire, prefix: new HarmonyMethod(typeof(LaserPulse), nameof(Trigger)) { priority = Priority.Low });
            }
            catch (Exception e) { broken = true; Plugin.Log.LogWarning("Laser pulse mode not available (the laser fires its steady beam): " + e.Message); }
        }

        // "Long-range pulse laser": read live; joined to a host, that host's choice counts, or the standard if none is shared (Modes). The damage is always worked out by the server's own setting.
        internal const string FarKey = "Long-range pulse laser";
        internal const string FarText = "The pulse laser kills aircraft from up to 5 km and damages them up to 12 km. Off (standard): it kills inside 2 km, and the damage falls off from there to nothing at 8 km. Online the host's choice counts.";
        internal static BepInEx.Configuration.ConfigEntry<bool> FarOn;
        static bool Far => FarOn != null && Modes.ReadServerSide(FarOn);
        static readonly HashSet<WeaponInfo> Infos = new HashSet<WeaponInfo>();              // the pulse lasers' own WeaponInfos: the HUD shows their true reach

        internal static void BindFar(BepInEx.Configuration.ConfigFile config)
        {
            FarOn = Modes.Shared(config.Bind(HadesDefence.Section, FarKey, false, FarText), "farpulse");
            Modes.Changed += ShowReach;
        }

        static void ShowReach()
        {
            foreach (var i in Infos) if (i != null) i.targetRequirements.maxRange = PulseRules.Reach(Far);
        }

        // the automatic defence off for a while after a pulse
        internal static bool Recovering(Aircraft ac) => ac != null && Fitted.TryGetValue(ac, out var s) && Time.timeSinceLevelLoad < s.recoverUntil;

        internal static bool Recharging(Aircraft ac) => ac != null && Fitted.TryGetValue(ac, out var s) && Time.timeSinceLevelLoad < s.readyAt;

        static State Of(Laser laser)
        {
            if (States.TryGetValue(laser, out var s)) return s;
            var ac = LaserTurret.AircraftOf(laser);
            if (ac == null) return null;                                        // not on an aircraft (yet): asked again, nothing cached
            s = new State { aircraft = ac };
            if (NxOwn.Is(ac)) s.cfg = Read(ac, laser);
            States.Add(laser, s);
            if (s.cfg != null)
            {
                Fitted.Remove(ac); Fitted.Add(ac, s);
                Infos.Add(laser.info); ShowReach();
            }
            return s;
        }

        // the marker's numbers for this laser's mount (the clone's WeaponInfo is <mount>_info); null = no pulse mode
        static Config Read(Aircraft ac, Laser laser)
        {
            var marker = ac.transform.Find(MarkerName);
            if (marker == null || laser.info == null) return null;
            string mount = laser.info.name.Replace("(Clone)", "");
            if (mount.EndsWith("_info", StringComparison.Ordinal)) mount = mount.Substring(0, mount.Length - 5);
            if (!mount.EndsWith("_pulse", StringComparison.Ordinal)) return null;       // the steady laser
            mount = mount.Substring(0, mount.Length - 6);
            var p = new Dictionary<string, string>();
            for (int i = 0; i < marker.childCount; i++)
            {
                string n = marker.GetChild(i).name; int eq = n.IndexOf('=');
                if (eq > 0 && n.StartsWith(mount + ".", StringComparison.Ordinal)) p[n.Substring(mount.Length + 1, eq - mount.Length - 1)] = n.Substring(eq + 1);
            }
            float F(string k) => float.Parse(p[k], NumberStyles.Float, CultureInfo.InvariantCulture);
            try
            {
                var c = new Config
                {
                    report = p["report"], energy = F("energy"), pierce = F("pierce"), blast = F("blast"), cooldown = F("cooldown"), recovery = F("recovery"),
                    burnPerS = F("burn_per_s"), burnS = F("burn_s"), burst = F("burst"), beamScale = F("beam_scale"),
                };
                if (!(c.energy > 0f && c.pierce > 0f && c.blast >= 0f && c.burst > 0f && c.cooldown >= c.burst)) throw new FormatException("a value is out of range");
                Plugin.Log.LogInfo($"Laser pulse on {ac.name}: {mount}, {c.energy:0} kJ, pierce {c.pierce:0} blast {c.blast:0.##}, every {c.cooldown:0.#} s, defence off {c.recovery:0.#} s after, fire {c.burnPerS:0.#} x {c.burnS:0.#} s");
                return c;
            }
            catch (Exception e) { Plugin.Log.LogWarning($"Laser pulse on {ac.name}: marker not usable for {mount} ({e.Message}); steady beam"); return null; }
        }

        // True only while a body hit is dealt: it does not reach the pilot, who dies by the cockpit shot, and so only inside KillRange (the director, 2026-12-22: "it should only kill at
        // like 1-2"). Fire, a crash or being torn apart can still kill him afterwards. Not with the long-range setting.
        static bool sparePilot;
        static bool PilotHit() => !sparePilot;

        // the trigger on the machine that simulates the aircraft: refused while the pulse laser is recharging or the capacitor cannot fill a pulse
        static bool Trigger(WeaponStation __instance, Unit owner)
        {
            if (broken) return true;
            try
            {
                var ac = owner as Aircraft;
                if (ac == null || !ac.LocalSim) return true;
                Laser laser = null;
                var ws = __instance.Weapons;
                for (int i = 0; ws != null && i < ws.Count; i++) if (ws[i] is Laser l) { laser = l; break; }
                if (laser == null) return true;
                var s = Of(laser);
                if (s == null || s.cfg == null) return true;
                var ps = ac.GetPowerSupply();
                float now = Time.timeSinceLevelLoad;
                bool pulled = now - s.askedAt > 0.25f;            // a new pull of the trigger, not one still held
                s.askedAt = now;
                if (PulseRules.TriggerAllowed(now, s.burstUntil, s.readyAt, ps != null ? ps.GetChargeKJ() : 0f, s.cfg.energy)) return true;
#if NXF_ARGUS
                if (pulled && SceneSingleton<CombatHUD>.i != null && SceneSingleton<CombatHUD>.i.aircraft == ac) ArgusAudio.Click(Tone.Deny);
#endif
                if (now - s.toldAt > 2f && now >= s.readyAt) { s.toldAt = now; Tell(ac, s.cfg.report + ": charging", 1.5f); }
                return false;
            }
            catch (Exception e) { broken = true; Plugin.Log.LogError("Laser pulse trigger failed (steady beam from now on): " + e); return true; }
        }

        static void Before(Laser __instance, out State __state)
        {
            __state = null;
            if (broken) return;
            try
            {
                if (!fireRef(__instance)) return;
                var s = Of(__instance);
                if (s == null || s.cfg == null) return;
                if (s.baseScale < 0f) s.baseScale = scaleRef(__instance);
                float now = Time.timeSinceLevelLoad;
                bool own = s.aircraft.LocalSim;
                int step = PulseRules.Step(now, s.burstUntil, s.readyAt, own ? 0f : Mathf.Min(Slack, s.cfg.cooldown * 0.2f));
                var ps = s.aircraft.GetPowerSupply();
                if (step == PulseRules.Held || (step == PulseRules.New && own && (ps == null || ps.GetChargeKJ() < s.cfg.energy))) { fireRef(__instance) = false; return; }
                // the game aims and draws the beam; its own damage tick and power draw are held off for this step (After puts the setting back)
                __state = s;
                s.vehicular = vehicularRef(__instance);
                vehicularRef(__instance) = true;
                tickRef(__instance) = now;
                scaleRef(__instance) = s.baseScale * s.cfg.beamScale;
            }
            catch (Exception e) { broken = true; Plugin.Log.LogError("Laser pulse failed (steady beam from now on): " + e); }
        }

        static void After(Laser __instance, State __state)
        {
            if (__state == null) return;
            try
            {
                vehicularRef(__instance) = __state.vehicular;
                float now = Time.timeSinceLevelLoad;
                var beam = beamRef(__instance);
                if (beam == null) return;
                bool onTarget = beam.enabled;
                beam.enabled = false;                                                           // a pulse is a bolt, never the game's held beam
                var hum = sourcesRef(__instance);                                                // nor its held sound: no sustained hum and no power-down tail
                if (hum != null && hum.Length > 1 && hum[1] != null && hum[1].isPlaying) hum[1].Stop();
                fireTimeRef(__instance) = 0f;
                if (!onTarget || now < __state.burstUntil) return;                              // off target: nothing used; inside a burst: already dealt
                Shoot(__instance, __state, now);
            }
            catch (Exception e) { broken = true; Plugin.Log.LogError("Laser pulse failed (steady beam from now on): " + e); }
        }

        static void Shoot(Laser laser, State s, float now)
        {
            var c = s.cfg; var ac = s.aircraft;
            s.burstUntil = now + c.burst; s.readyAt = now + c.cooldown; s.recoverUntil = now + c.recovery;
            var ps = ac.GetPowerSupply();
            // exactly energyKJ off the capacitor, whatever its charge: DrawPower hands out request x supply-at-charge, so the request is scaled back up
            if (ps != null) ps.DrawPower(c.energy / (Mathf.Max(0.05f, ps.GetPowerAvailable()) * Time.fixedDeltaTime));
            if (now - s.shotAt > 1.5f) Tell(ac, c.report, 1.5f);      // once per burst of fire, not once per pulse
            s.shotAt = now;

            // the game's own line for this step (Laser.FixedUpdate): from the beam's origin to the aim point
            var dt = dirRef(laser);
            var mount = laser.transform;
            var target = targetRef(laser);
            var part = AimPart(s, target, partRef(laser));
            Vector3 aim = part != null ? part.position : mount.position + mount.forward * 20000f;
            if (target != null && ac.NetworkHQ != null && !ac.NetworkHQ.IsTargetBeingTracked(target) && ac.NetworkHQ.TryGetKnownPosition(target, out var known)) aim = known.ToLocalPosition();
            if (dt == null) return;
            bool struckSomething = Physics.Linecast(dt.position, aim + (aim - dt.position).normalized * Through, out var hit, ~(int)PhysicsLayers.ExclusionZonesMask);
            Volley(laser, s, dt.position, struckSomething ? hit.point : dt.position + Vector3.ClampMagnitude(aim - dt.position, BoltRange));
            if (!struckSomething) return;
            Vector3 dir = (hit.point - dt.position).normalized;
            var struck = hit.collider.GetComponent<IDamageable>();
            if (struck != null && struck.GetUnit() == ac) return;                               // the turret checks the line to the target's centre; this one may pass closer
            Impact(hit, dir, struck != null);
            var curve = curveRef(laser);
            float share = PulseRules.Share(curve != null ? curve.Evaluate(hit.distance) : 1f);
            bool air = struck != null && struck.GetUnit() is Aircraft;
            if (air) share *= PulseRules.AirShare(hit.distance, Far);
            if (share <= 0f) return;
            if (NetworkManagerNuclearOption.i.Server.Active)
            {
                float blast = PulseRules.Blast(air ? c.blast * PulseRules.AirBlastAt(hit.distance, Far) : c.blast, share, hit.distance, air ? AirBlastClear : BlastClear);
                if (air && !s.deep)
                {
                    // a body hit stops at the piece it strikes: one from behind went down the whole fuselage and killed the pilot with the first pulse, at any range
                    sparePilot = !Far;
                    try
                    {
                        if (blast > 0f) DamageEffects.BlastFrag(blast, hit.point - dir * 0.1f, ac.persistentID, PersistentID.None);
                        struck.TakeDamage(PulseRules.Square(Vector3.Dot(dir, -hit.normal)) * c.pierce * share, 0f, 1f, 0f, 0f, ac.persistentID);
                    }
                    finally { sparePilot = false; }
                }
                else DamageEffects.ArmorPenetrate(hit.point - dir * 0.1f, dir * ShellSpeed, ShellSpeed, c.pierce * share, blast, ac.persistentID);
            }
            if (struck == null) return;
            var unit = struck.GetUnit();
            var hud = SceneSingleton<CombatHUD>.i;
            if (unit != null && hud != null && hud.aircraft == ac) hud.DisplayHit(hit.point.ToGlobalPosition(), unit);
            if (c.burnS > 0f && c.burnPerS > 0f) Ignite(hit, c, ac.persistentID);
        }

        // Which piece of the target: the game itself aims at the target's centre since 2026-12-21, so the pulse keeps its own choice, a new one when that piece is shot off or wrecked.
        // A missile is aimed at whole. `centre` is the game's own aim (null = no target: straight ahead).
        static Transform AimPart(State s, Unit target, Transform centre)
        {
            if (target == null || target is Missile) { s.aimedAt = null; s.aimPart = null; return centre; }
            if (target is Aircraft victim)
            {
                float now = Time.timeSinceLevelLoad;
                s.turn = PulseRules.Turn(s.turn, s.aimedAt == target, now - s.aimedLast); s.aimedAt = target; s.aimedLast = now;
                float range = Vector3.Distance(victim.transform.position, s.aircraft.transform.position);
                var cockpit = PulseRules.AtCockpit(s.turn, s.cfg.pierce, range, Far) ? Cockpit(victim) : null;
                s.deep = cockpit != null;
                return cockpit ?? Body(victim) ?? centre;
            }
            if (s.aimedAt == target && Usable(s.aimPart)) return s.aimPart;
            s.aimedAt = target; s.aimPart = null;
            for (int i = 0; i < 8 && !Usable(s.aimPart); i++) s.aimPart = target.GetRandomPart();
            return s.aimPart != null ? s.aimPart : centre;
        }

        // An aircraft is taken apart (the director, 2026-12-22: "it isn't really destroying aircraft like I want"): pulses break the body, then one goes through the cockpit. The game
        // counts an aircraft destroyed only when its pilot is dead, so one stripped to its cockpit still "lived"; a random piece was mostly wing. How many body hits come first, and
        // from how far the cockpit can be hit, is the balance (the director the same day: "a little too strong ... it's hit scan so it needs better balance"): PulseRules.AtCockpit.
        static Transform Cockpit(Aircraft victim)
        {
            var pilot = victim.pilots != null && victim.pilots.Length > 0 ? victim.pilots[0] : null;
            return pilot != null && !pilot.dead && !pilot.ejected ? pilot.transform : null;
        }

        // the whole piece nearest the middle of what is still attached, then the next one out
        static Transform Body(Aircraft victim)
        {
            var parts = victim.GetAllParts();
            Vector3 sum = Vector3.zero; int n = 0;
            foreach (var p in parts) if (p != null && Usable(p.transform)) { sum += p.transform.position; n++; }
            if (n == 0) return null;
            Vector3 middle = sum / n;
            Transform best = null; float least = float.MaxValue;
            foreach (var p in parts)
            {
                if (p == null || !Usable(p.transform)) continue;
                float d = (p.transform.position - middle).sqrMagnitude;
                if (d < least) { least = d; best = p.transform; }
            }
            return best;
        }

        static bool Usable(Transform t)
        {
            if (t == null) return false;
            var part = t.GetComponent<UnitPart>();
            return part == null || (!part.IsDetached() && part.hitPoints > 0f);
        }

        // the visible shot: copies of the laser's own beam mesh cut to a short length, flying from the muzzle to the struck point. Cosmetic only; the damage is dealt by Shoot.
        static void Volley(Laser laser, State s, Vector3 from, Vector3 to)
        {
            var beam = beamRef(laser);
            if (beam == null || Datum.origin == null || (to - from).sqrMagnitude < 1f) return;
            float width = (s.baseScale > 0f ? s.baseScale : scaleRef(laser)) * s.cfg.beamScale;
            var go = UnityEngine.Object.Instantiate(beam.gameObject, Datum.origin);
            go.name = "NX_LaserBolt";
            var bolt = go.AddComponent<LaserBolt>();
            bolt.body = go.GetComponent<Renderer>();
            bolt.from = Datum.origin.InverseTransformPoint(from);
            bolt.to = Datum.origin.InverseTransformPoint(to);
            bolt.length = BoltLength; bolt.speed = BoltSpeed; bolt.width = width;
            bolt.body.enabled = false;
            FindCannon();
            var sources = sourcesRef(laser); var clip = boom != null ? boom : soundRef(laser);
            if (sources != null && sources.Length > 0 && sources[0] != null && clip != null) sources[0].PlayOneShot(clip);
        }

        // the game's heaviest aircraft cannon that is loaded (57 mm pod first, then 30 / 27 mm): its impact effects and shot sound. None found = flash, flame and the laser's own sound
        static void FindCannon()
        {
            if (gunSearched) return;
            gunSearched = true;
            try
            {
                var armorF = AccessTools.Field(typeof(Gun), "impactEffectArmor");
                var groundF = AccessTools.Field(typeof(Gun), "impactEffectGround");
                var soundsF = AccessTools.Field(typeof(Gun), "fireSounds");
                var guns = Resources.FindObjectsOfTypeAll<Gun>();
                foreach (var calibre in new[] { "57mm", "30mm", "27mm" })
                {
                    foreach (var g in guns)
                    {
                        if (g == null || g.info == null || g.info.name.IndexOf(calibre, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        var armor = armorF != null ? armorF.GetValue(g) as GameObject : null;
                        if (armor == null) continue;
                        hitArmor = armor;
                        hitGround = groundF != null ? groundF.GetValue(g) as GameObject : null;
                        var clips = soundsF != null ? soundsF.GetValue(g) as AudioClip[] : null;
                        boom = clips != null && clips.Length > 0 ? clips[0] : null;
                        Plugin.Log.LogInfo($"Laser pulse: impact effects from {g.info.name}" + (boom != null ? " with its shot sound" : ""));
                        return;
                    }
                }
                Plugin.Log.LogWarning("Laser pulse: no cannon loaded to borrow impact effects from");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Laser pulse: cannon effects not available: " + e.Message); }
        }

        // where a pulse lands: a bright flash and a short lick of the game's flame (cosmetic)
        static void Impact(RaycastHit hit, Vector3 dir, bool armour)
        {
            FindCannon();
            var shell = armour ? hitArmor : hitGround;
            var effects = SceneSingleton<ParticleEffectManager>.i;
            if (shell != null && effects != null)
                effects.GetPrefabEffect(shell)?.Play(hit.point, Quaternion.LookRotation(Vector3.Reflect(dir, hit.normal) + hit.normal, Vector3.up));
            var go = new GameObject("NX_LaserHit");
            go.transform.SetParent(hit.collider.transform, false);
            go.transform.position = hit.point + hit.normal * 0.4f;
            var light = go.AddComponent<Light>();
            light.type = LightType.Point; light.color = new Color(1f, 0.55f, 0.25f); light.range = 30f; light.intensity = 12f;
            go.AddComponent<LaserFlash>().light = light;
            var f = Flame();
            if (f != null) UnityEngine.Object.Destroy(UnityEngine.Object.Instantiate(f, go.transform), HitFire);
            UnityEngine.Object.Destroy(go, HitFire);
        }

        static GameObject Flame()
        {
            if (flame == null && !flameMissing)
            {
                foreach (var d in Resources.FindObjectsOfTypeAll<DamageParticles>())
                    if (d != null && d.name == FlameName && !d.gameObject.scene.IsValid()) { flame = d.gameObject; break; }
                if (flame == null) { flameMissing = true; Plugin.Log.LogWarning($"Laser pulse: the game's {FlameName} effect is not loaded; fires burn without a flame"); }
            }
            return flame;
        }

        static void Ignite(RaycastHit hit, Config c, PersistentID dealer)
        {
            int ticks = Mathf.RoundToInt(c.burnS);
            // one fire per part: a stream of pulses keeps it burning, it does not stack a fire for every pulse
            foreach (Transform child in hit.collider.transform)
            {
                var old = child.GetComponent<LaserBurn>();
                if (old != null && old.target == hit.collider) { old.ticks = ticks; return; }
            }
            var go = new GameObject("NX_LaserBurn");
            go.transform.SetParent(hit.collider.transform, false);
            go.transform.position = hit.point;
            var burn = go.AddComponent<LaserBurn>();
            burn.target = hit.collider; burn.perTick = c.burnPerS; burn.ticks = ticks; burn.dealer = dealer;
            var f = Flame();
            // the flame may re-parent itself (DamageParticles), so it is removed on its own clock
            if (f != null) UnityEngine.Object.Destroy(UnityEngine.Object.Instantiate(f, go.transform), c.burnS);
        }

        static void Tell(Aircraft ac, string text, float seconds)
        {
            var hud = SceneSingleton<CombatHUD>.i;
            if (hud == null || hud.aircraft != ac) return;
            var report = SceneSingleton<AircraftActionsReport>.i;
            if (report != null) report.ReportText(text, seconds);
        }
    }

    public sealed class LaserFlash : MonoBehaviour
    {
        internal new Light light;
        void Update() { if (light != null) light.intensity = Mathf.MoveTowards(light.intensity, 0f, 90f * Time.deltaTime); }
    }

    // one bolt of a pulse: from, to and its own position are kept in the floating origin's frame, so an origin shift moves them together
    public sealed class LaserBolt : MonoBehaviour
    {
        internal Renderer body;
        internal Vector3 from, to;
        internal float length, speed, width;
        float gone;

        void Update()
        {
            gone += speed * Time.deltaTime;
            float distance = Vector3.Distance(from, to);
            float tail = Mathf.Max(0f, gone - length), head = Mathf.Min(gone, distance);
            if (tail >= distance || body == null) { Destroy(gameObject); return; }
            var dir = (to - from) / distance;
            transform.localPosition = from + dir * tail;
            transform.localRotation = Quaternion.LookRotation(dir);
            transform.localScale = new Vector3(width, width, Mathf.Max(0.1f, head - tail));
            body.enabled = true;
        }
    }

    // one fire started by a pulse, on the struck part: a damage tick a second (server), then gone; it dies with the part
    public sealed class LaserBurn : MonoBehaviour
    {
        internal Collider target;
        internal float perTick;
        internal int ticks;
        internal PersistentID dealer;
        float since;

        void FixedUpdate()
        {
            since += Time.fixedDeltaTime;
            if (since < 1f) return;
            since -= 1f;
            var hit = target != null ? target.GetComponent<IDamageable>() : null;
            if (hit != null && NetworkManagerNuclearOption.i.Server.Active) hit.TakeDamage(0f, 0f, 1f, perTick, 0f, dealer);
            if (--ticks <= 0 || hit == null) Destroy(gameObject);
        }
    }
}
#endif
