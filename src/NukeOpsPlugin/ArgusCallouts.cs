using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // The calls that come from the jet itself (flight envelope, damage, fire, fuel, countermeasures, weapons, missile launch),
    // looked at five times a second; and the ARGUS voice put in place of the game's stall and overspeed sounds on this jet.
    internal sealed partial class ArgusAudio
    {
        Aircraft watched;
        FcsShaper fcs;
        Turbojet[] engines;
        FlareEjector[] flareEjectors;
        bool radarJammer;           // the countermeasure the pilot jams with (not a jamming pod)
        readonly Missile[] launches = new Missile[16];
        int launchAt, flareFull;
        float nextWatch, nextLaunch;
        bool hadWeapons, hadStores;
        DamageSide engineSaid, wingSaid;
        uint lostSaid;
        bool burning;
        bool doomed;
        Excursion flaresOut, aoa, overG, slow, sink, fuelLow, flaresLow, empty, gunsOnly;

        readonly System.Collections.Generic.Queue<Tone> damageQueue = new System.Collections.Generic.Queue<Tone>();
        float nextDamage;

        void Adopt(Aircraft ac)
        {
            watched = ac;
            fcs = ac.GetComponent<FcsShaper>();
            engines = TalosBus.FindPartComponents<Turbojet>(ac);
            flareEjectors = TalosBus.FindPartComponents<FlareEjector>(ac);
            radarJammer = TalosBus.FindPartComponents<RadarJammer>(ac).Length > 0;
            flareFull = Flares();
            System.Array.Clear(launches, 0, launches.Length);
            damageQueue.Clear();
            nextDamage = 0f;
            hadWeapons = hadStores = false;
            engineSaid = wingSaid = DamageSide.None;
            lostSaid = 0;
            burning = doomed = false;
            flaresOut = default;
            AdoptContacts();
            AdoptLaser();
            aoa = overG = slow = sink = fuelLow = flaresLow = empty = gunsOnly = default;
        }

        int Flares()
        {
            int n = 0;
            foreach (var e in flareEjectors) if (e != null) n += e.ammo;
            return n;
        }

        void Watch(TalosBus bus)
        {
            float now = Time.time;
            var ac = bus.Jet;
            if (ac == null || now < nextWatch) return;
            nextWatch = now + 0.2f;
            if (ac != watched) Adopt(ac);
            if (ac.rb == null) return;
            bool airborne = ac.radarAlt > 15f && !ac.gearDeployed;
            WatchDamage(bus, now);
            WatchFlight(bus, ac, airborne, now);
            WatchStores(bus, ac, airborne, now);
            WatchLaunches(bus, ac, now);
            WatchDefence(bus, ac, now);
            WatchOwnShots(bus, ac, now);
            WatchContacts(bus, ac, now);
            // no wings, or no engines with the ground coming: there is no flying it home
            const DamageSide both = DamageSide.Left | DamageSide.Right;
            doomed = airborne && !ac.HasEjected()
                && ((bus.WingSide & both) == both || ((bus.EngineSide & both) == both && ac.radarAlt < 600f && ac.rb.velocity.y < -15f));
        }

        void WatchDamage(TalosBus bus, float now)
        {
            bool burns = false;
            foreach (var jet in engines) burns |= jet != null && Burning(jet);
            burning = burns;
            var engine = bus.EngineSide;
            // which engine, as the game's own voice said before ARGUS replaced it (director 2026-12-16)
            var lostEngine = engine & ~engineSaid;
            if (lostEngine != 0)
                damageQueue.Enqueue(lostEngine == DamageSide.Left ? Tone.EngineLeft : lostEngine == DamageSide.Right ? Tone.EngineRight : Tone.Engine);
            engineSaid = engine;
            var wing = bus.WingSide;
            if ((wing & ~wingSaid) != 0)
                damageQueue.Enqueue(wing == DamageSide.Left ? Tone.WingLeft : wing == DamageSide.Right ? Tone.WingRight : Tone.Wings);
            wingSaid = wing;
            uint fresh = bus.LostParts & ~lostSaid;
            lostSaid = bus.LostParts;
            for (int i = 0; fresh != 0; i++, fresh >>= 1)
            {
                var name = (fresh & 1u) != 0 ? bus.LossLabel(i) : null;
                if (name == null || !(name.Contains("ELEVON") || name.Contains("RUDDER") || name.Contains("SLAT") || name.Contains("CANARD")
                    || name.Contains("FLAP") || name.Contains("STAB"))) continue;
                damageQueue.Enqueue(Tone.Controls);
                break;
            }
            if (damageQueue.Count > 0 && Time.unscaledTime >= nextDamage && board.Free(Time.unscaledTime))
            {
                var next = damageQueue.Peek();
                if (Play(next, 0f, false))
                {
                    damageQueue.Dequeue();
                    var clip = Clip(next);
                    nextDamage = Time.unscaledTime + (clip != null ? clip.length : 1f) + 0.15f;
                }
            }
        }

        static AccessTools.FieldRef<Turbojet, bool> engineFire;
        static bool Burning(Turbojet jet) => (engineFire ??= AccessTools.FieldRefAccess<Turbojet, bool>("engineFire"))(jet);

        // True from when the jet gets there until it has clearly left; Repeats() sounds it for that long.
        void WatchFlight(TalosBus bus, Aircraft ac, bool airborne, float now)
        {
            var cues = bus.Sounds;
            bool fresh = Time.time < cues.Until;
            var handling = fcs != null ? fcs.Handling : null;
            bool upright = handling == null || handling.Slide < 0.05f;      // a deliberate post-stall slide is not a surprise
            if (handling != null)
            {
                float alpha = handling.Alpha, max = handling.MaxAlpha;
                aoa.Update(airborne && upright && ac.speed > 50f && max > 5f && alpha >= max - 1.5f, !airborne || alpha < max - 3f, now, 0.5f);
                var parameters = ac.GetAircraftParameters();
                float limit = parameters != null ? parameters.aircraftGLimit : 9f;
                overG.Update(airborne && handling.G >= limit + 0.3f, !airborne || handling.G < limit - 0.5f, now, 0.2f);
            }
            var info = ac.definition != null ? ac.definition.aircraftInfo : null;
            float stall = info != null ? info.stallSpeed / 3.6f : 0f;       // the game keeps it in km/h
            slow.Update(airborne && upright && stall > 0f && ac.radarAlt > 30f && ac.speed < stall * 1.15f, !airborne || ac.speed > stall * 1.3f, now, 1f);
            float climb = ac.rb.velocity.y;
            bool ground = fresh && (cues.PullUp || cues.Terrain);           // the visor's own ground call has it
            sink.Update(airborne && !ground && ac.radarAlt < 500f && climb < -35f, !airborne || climb > -25f, now, 0.5f);
        }

        void WatchStores(TalosBus bus, Aircraft ac, bool airborne, float now)
        {
            float kg = 0f;
            var tanks = ac.GetFuelTanks();
            for (int i = 0; tanks != null && i < tanks.Count; i++)
                if (tanks[i] != null) kg += tanks[i].GetLevel();
            int reserve = bus.Reserve;
            if (fuelLow.Update(airborne && reserve > 0 && kg <= reserve * 1.5f && kg > reserve, kg > reserve * 2f, now, 2f))
                Play(Tone.FuelLow, 0f, false);
            int flares = Flares();
            if (flaresLow.Update(flareFull > 0 && flares * 4 <= flareFull, flares * 2 > flareFull, now, 0f)) Play(Tone.FlaresLow, 0f, false);
            if (flaresOut.Update(flareFull > 0 && flares == 0, flares > 0, now, 0f)) Play(Tone.FlaresOut, 0f, false);
            Count(ac, out int missiles, out int bombs, out int guns);
            int stores = missiles + bombs, rounds = stores + guns;
            hadStores |= stores > 0;
            hadWeapons |= rounds > 0;
            if (gunsOnly.Update(airborne && hadStores && stores == 0 && guns > 0, stores > 0, now, 1f)) Play(Tone.GunsOnly, 0f, false);
            if (empty.Update(airborne && hadWeapons && rounds == 0, rounds > 0, now, 1f)) Play(Tone.Winchester, 0f, false);
        }

        // A missile not seen before, once its direction is known.
        void WatchLaunches(TalosBus bus, Aircraft ac, float now)
        {
            if (now < nextLaunch) return;
            var talos = bus.Talos;
            for (int i = 0; i < talos.Count; i++)
            {
                var threat = bus.Threat(i);
                if (!(threat.Unit is Missile missile) || missile == null || !threat.BearingKnown
                    || System.Array.IndexOf(launches, missile) >= 0) continue;
                launches[launchAt] = missile;
                launchRange[launchAt] = 0f;
                launchAt = (launchAt + 1) % launches.Length;
                nextLaunch = now + 2f;
                float bearing = ArgusRules.RelativeHeading(threat.Bearing, TalosBus.Heading(ac.transform.forward));
                var call = ArgusAudioRules.Launch(bearing);
                Tone? height = null;
                if (threat.Positioned)
                {
                    var delta = threat.Position - ac.GlobalPosition().AsVector3();
                    height = ArgusAudioRules.Height(Mathf.Atan2(delta.y, new Vector2(delta.x, delta.z).magnitude) * Mathf.Rad2Deg);
                }
                Play(call, Pan(bearing), false, height.HasValue ? WithHeight(call, height.Value) : null);
                return;
            }
        }

        // "Missile launch, three o'clock! Low.": the height joined on. null = a piece is missing, so the plain call is said.
        AudioClip WithHeight(Tone call, Tone height)
        {
            bool chained = board.WordsOnly(call, Time.unscaledTime);
            long key = ((long)call << 32) | ((long)((int)height + 1) << 16) | (chained ? 1L : 0L);
            if (reports.TryGetValue(key, out var clip)) return clip;
            var said = Voice(call.ToString(), out int rate);
            var at = Voice(height.ToString(), out _);
            var lead = chained ? null : Voice(call + ".lead", out _);
            if (said == null || at == null || (!chained && lead == null)) return null;
            if (reports.Count >= KeptReports) ForgetReports();
            return reports[key] = Make("ARGUS_" + call, chained ? ArgusAudioRules.Join(said, at) : ArgusAudioRules.Join(lead, said, at), rate);
        }

        // Every frame: what is still true is still sounding. The worst of a kind speaks for it (stall over angle of attack over airspeed).
        void Repeats(TalosBus bus, bool groundCall)
        {
            var ac = bus.Jet;
            if (ac == null || ac.disabled)              // a lost jet stops sounding
            {
                Bed(null, Time.unscaledTime);
                board.Reset();
                return;
            }
            // the game runs its (now silent) horn exactly while the wing is stalled
            var horn = stallApp != null ? hornOf(stallApp) : null;
            bool stalled = horn != null && silent != null && horn.clip == silent && horn.isPlaying;
            bool fast = speedApp != null && ac.speed > overspeedAtOf(speedApp);
            Loop(Tone.Eject, doomed, 0f);
            Loop(Tone.Stall, stalled, 0f);
            Loop(Tone.Overspeed, fast, 0f);
            Loop(Tone.EngineFire, burning, 0f);
            Loop(Tone.OverG, overG.Holding, 0f);
            Loop(Tone.Sink, sink.Holding && !groundCall, 0f);
            Loop(Tone.Aoa, aoa.Holding && !stalled, 0f);
            Loop(Tone.Slow, slow.Holding && !stalled && !aoa.Holding, 0f);
            Loop(Tone.Jam, jamOn, 0f);
            Loop(Tone.Throttle, throttleOn, 0f);
            Bed(stalled ? Tone.StallBed : fast && !board.Hushed(Tone.Overspeed) ? Tone.OverspeedBed
                : aoa.Holding && !board.Hushed(Tone.Aoa) ? Tone.AoaBed : (Tone?)null, Time.unscaledTime);
        }

        // ---- The game's stall horn, stall voice and overspeed voice: silenced on this jet, ARGUS sounds them instead ----

        static AccessTools.FieldRef<AoADisplay, AudioClip> stallVoiceOf, stallHornOf;
        static AccessTools.FieldRef<AoADisplay, AudioSource> hornOf;
        static AccessTools.FieldRef<SpeedGauge, AudioClip> overspeedOf;
        static AccessTools.FieldRef<SpeedGauge, float> overspeedAtOf;
        AoADisplay stallApp;
        SpeedGauge speedApp;
        AudioClip gameStallVoice, gameStallHorn, gameOverspeed, silent;
        float nextFind;
        GaugeSearch stallSearch, speedSearch;

        // Searching the whole scene is slow, and a HUD without the gauge never ends the search: every second at first, then ever
        // more rarely, down to once in half a minute.
        struct GaugeSearch
        {
            float next, gap;
            internal bool Due(float now)
            {
                if (now < next) return false;
                gap = Mathf.Clamp(gap * 1.6f, 1f, 30f);
                next = now + gap;
                return true;
            }
        }

        void GameSounds()
        {
            if (!ArgusOptions.GameSounds || Clip(Tone.Stall) == null)
            {
                RestoreGameSounds();
                return;
            }
            if (Time.unscaledTime < nextFind) return;
            nextFind = Time.unscaledTime + 1f;
            stallVoiceOf ??= AccessTools.FieldRefAccess<AoADisplay, AudioClip>("stallVoice");
            stallHornOf ??= AccessTools.FieldRefAccess<AoADisplay, AudioClip>("stallHorn");
            hornOf ??= AccessTools.FieldRefAccess<AoADisplay, AudioSource>("hornSource");
            overspeedOf ??= AccessTools.FieldRefAccess<SpeedGauge, AudioClip>("overspeedVoice");
            overspeedAtOf ??= AccessTools.FieldRefAccess<SpeedGauge, float>("overspeedThreshold");
            if (silent == null) silent = Make("ARGUS_silent", new float[ArgusAudioRules.Rate], ArgusAudioRules.Rate);
            if (stallApp == null && (stallApp = gauge != null ? gauge : stallSearch.Due(Time.unscaledTime) ? FindObjectOfType<AoADisplay>() : null) != null)
            {
                stallSearch = default;
                gameStallVoice = stallVoiceOf(stallApp);
                gameStallHorn = stallHornOf(stallApp);
            }
            if (stallApp != null)
            {
                stallVoiceOf(stallApp) = silent;
                stallHornOf(stallApp) = silent;
                var horn = hornOf(stallApp);
                if (horn != null && horn.clip != silent)
                {
                    horn.Stop();
                    horn.clip = silent;
                }
            }
            if (speedApp == null && speedSearch.Due(Time.unscaledTime) && (speedApp = FindObjectOfType<SpeedGauge>()) != null)
            {
                speedSearch = default;
                gameOverspeed = overspeedOf(speedApp);
            }
            if (speedApp != null) overspeedOf(speedApp) = silent;
        }

        void RestoreGameSounds()
        {
            if (stallApp != null)
            {
                stallVoiceOf(stallApp) = gameStallVoice;
                stallHornOf(stallApp) = gameStallHorn;
                var horn = hornOf(stallApp);
                if (horn != null)
                {
                    horn.Stop();
                    horn.clip = gameStallHorn;
                }
            }
            if (speedApp != null) overspeedOf(speedApp) = gameOverspeed;
            stallApp = null;
            speedApp = null;
            stallSearch = speedSearch = default;
            nextFind = 0f;
        }
    }
}
