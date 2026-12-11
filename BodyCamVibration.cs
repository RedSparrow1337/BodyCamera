using UnityEngine;

namespace BodyCamera
{
    internal struct BodyCamVibration
    {
        private static readonly float Seed = (float)new System.Random().NextDouble() * 1000f;
        private Vector3 _rotation;
        private float _weight;

        internal Vector3 Update(Vector3 velocity, bool grounded, float strength, float smoothing, float now, float dt)
        {
            if (strength <= 0f)
            {
                this = default;
                return Vector3.zero;
            }

            dt = Mathf.Clamp(dt, 0f, 0.1f);
            float speed = Mathf.Sqrt(velocity.x * velocity.x + velocity.z * velocity.z);
            float weight = grounded ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.08f, 0.85f, speed)) : 0f;
            _weight = Mathf.MoveTowards(_weight, weight, dt / (weight > _weight ? 0.15f : 0.18f));

            float time = Mathf.Repeat(now, 1000f);
            var raw = new Vector3(
                0.30f * Noise(Seed + 11f * time),
                0.25f * Noise(Seed + 9f * time),
                0.20f * Noise(Seed + 13f * time));
            Vector3 target = raw * (_weight * strength);
            float response = smoothing <= 0f ? 1f : 1f - Mathf.Exp(-dt / (0.046f * smoothing));
            _rotation = Vector3.Lerp(_rotation, target, response);
            return _rotation;
        }

        private static float Noise(float x)
        {
            int index = Mathf.FloorToInt(x);
            float f = x - index;
            float fade = f * f * f * (f * (f * 6f - 15f) + 10f);
            return 2f * Mathf.Lerp(Gradient(index) * f, Gradient(index + 1) * (f - 1f), fade);
        }

        private static float Gradient(int index)
        {
            uint value = unchecked((uint)index * 0x9E3779B9u);
            value ^= value >> 16;
            value = unchecked(value * 0x85EBCA6Bu);
            value ^= value >> 13;
            return (value & 0x00FFFFFFu) / 8388608f - 1f;
        }
    }
}
