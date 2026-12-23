namespace NukeOps.NX
{
    // Pure rules of the Huntsmen take-off lift (TakeoffLift.cs reads the game and applies them; tools/tests/test_takeoff_lift.py runs this file alone;
    // tools/nx_sim/takeoff_roll.py is the offline study the numbers come from).
    public static class TakeoffLiftRules
    {
        public const float BaseDeg = 5f;            // deg; forebody incidence through the whole take-off run: some weight comes off the wheels early
        public const float PullDeg = 8f;            // deg; added in proportion to the nose-up command
        public const float ArmThrottle = 0.7f;      // take-off power; a landing at low power never gets it
        public const float WheelRate = 1f;          // 1/s; arming, and dropping it on the wheels when the throttle comes back
        public const float AirFadeSeconds = 4f;     // s; gone this long after lift-off (left on in flight it costs pitch stability)
        public const float FullSpeed = 100f;        // m/s; same speed band as the slats
        public const float ZeroSpeed = 130f;        // m/s

        static float Clamp01(float x) => x < 0f ? 0f : x > 1f ? 1f : x;

        // how far the take-off lift is in (0..1), one physics step later
        public static float Step(float amount, bool onWheels, float throttle, float dt)
        {
            if (onWheels && throttle >= ArmThrottle) return Clamp01(amount + WheelRate * dt);
            return Clamp01(amount - (onWheels ? WheelRate : 1f / AirFadeSeconds) * dt);
        }

        // extra incidence (deg, + = more lift); pitch in the game's sign: - = nose up
        public static float Incidence(float amount, float speed, float pitch)
        {
            return (BaseDeg + PullDeg * Clamp01(-pitch)) * amount * Clamp01((ZeroSpeed - speed) / (ZeroSpeed - FullSpeed));
        }
    }
}
