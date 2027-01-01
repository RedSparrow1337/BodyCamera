using System;

namespace BodyCamera
{
    // Bend each row about the horizontal centre. Icons follow the same arc
    // as their neighbouring glyphs. The default struct is the identity.
    internal readonly struct OverlayCurve
    {
        private readonly float _halfWidth, _halfHeight, _amount;

        internal OverlayCurve(float width, float height, float strength)
        {
            _halfWidth = width * 0.5f;
            _halfHeight = height * 0.5f;
            _amount = width > 0 && height > 0 && float.IsFinite(strength)
                ? Math.Clamp(strength, 0f, 1f) * 45f * height / 1080f : 0f;
        }

        internal float Offset(float x, float y)
        {
            if (_amount == 0f) return 0f;
            float u = Math.Clamp((x - _halfWidth) / _halfWidth, -1f, 1f);
            float v = Math.Clamp((_halfHeight - y) / _halfHeight, -1f, 1f);
            return _amount * u * u * v;
        }
    }
}
