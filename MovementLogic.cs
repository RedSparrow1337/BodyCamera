using System;

namespace BodyCamera
{
    internal sealed class WalkSpeedMemory
    {
        internal float Speed { get; private set; }
        internal float Memo { get; private set; }
        private bool _valid, _pending;

        internal bool Observe(bool sprint, bool walkingState, float speed, float memo)
        {
            if (sprint)
            {
                _pending = _valid;
                return false;
            }
            if (!walkingState) return false;
            if (_pending)
            {
                _pending = false;
                return true;
            }
            if (float.IsFinite(speed) && speed >= 0f && float.IsFinite(memo))
            {
                Speed = speed;
                Memo = memo;
                _valid = true;
            }
            return false;
        }
    }

    internal sealed class LeanRoll
    {
        private float _restTilt, _restRoll;
        private float _correction, _correctedAt;
        internal bool Active { get; private set; }

        // Target is the input, animated is EFT's actual lean. Releasing Q/E
        // changes the former before the player finishes straightening up.
        internal float Filter(float target, float animated, float raw, bool moving, bool impact)
        {
            Active = float.IsFinite(animated) && Math.Abs(animated) > 0.001f;
            if (!Active || animated * _restTilt < 0f)
            {
                _restTilt = _restRoll = _correction = _correctedAt = 0f;
                return raw;
            }

            // Preserve the game's own kick in either direction. A transient hit
            // must never become the new resting roll or walking compensation.
            if (impact)
                return _correctedAt * animated > 0f
                    ? raw + _correction * Math.Clamp(animated / _correctedAt, 0f, 1f)
                    : raw;

            if (!moving && Math.Abs(target - animated) < 0.01f)
            {
                _restTilt = animated;
                _restRoll = raw;
                _correction = _correctedAt = 0f;
                return raw;
            }
            if (_restTilt == 0f) return raw;

            // Scale only the held angle with EFT's animation. There is no
            // sprint-specific reset, return timer, or write to MovementContext.
            float held = _restRoll * Math.Clamp(animated / _restTilt, 0f, 1f);
            float output = raw * held > 0f && Math.Abs(raw) > Math.Abs(held) ? raw : held;
            _correction = output - raw;
            _correctedAt = animated;
            return output;
        }
    }
}
