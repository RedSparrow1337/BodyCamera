using System;

namespace BodyCamera
{
    internal static class CameraClearance
    {
        // Include the first frame after Z, the ADS cut and the entire return blend.
        internal static bool SkipDeadZone(bool thirdWanted, float thirdBlend) =>
            thirdWanted || thirdBlend > 0f;

        internal static float ShoulderSide(float blend) => 1f - 2f * blend * blend * (3f - 2f * blend);

        internal static float Follow(float previous, float allowed, float dt) =>
            previous < 0f || allowed < previous ? allowed : allowed + (previous - allowed) * MathF.Exp(-5f * dt);

        internal static float CornerTarget(int hits, int lanes, float previous, float dt) =>
            hits == 0 ? previous * (1f - Math.Clamp(dt * 4f, 0f, 1f)) : Math.Clamp(-hits / (float)lanes, -1f, 1f);

        internal static float Limit(float allowed, float hitDistance) =>
            Math.Min(allowed, Math.Max(0f, hitDistance - 0.03f));
    }
}
