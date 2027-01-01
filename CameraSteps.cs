namespace BodyCamera
{
    // One instance per local camera. Only game events can start a step.
    internal sealed class CameraSteps
    {
        private int _foot;
        private float _lastChange = float.NegativeInfinity;
        private float _lastStep = float.NegativeInfinity;
        private bool _lastWasSprint;

        internal int SprintSounds { get; private set; }
        internal int SprintChanges { get; private set; }
        internal int SprintSteps { get; private set; }

        internal bool Observe(bool sprint, bool moving, bool grounded, float sign, bool sound, float now)
        {
            if (sprint && sound) SprintSounds++;
            if (!sprint || !moving || !grounded)
            {
                _foot = 0;
                _lastChange = float.NegativeInfinity;
            }
            if (!moving) return false;

            bool change = false;
            if (sprint && grounded)
            {
                // Ignore neutral frames between the two sides. The initial pose
                // establishes the current foot without creating a step.
                int foot = sign > 0.01f ? 1 : sign < -0.01f ? -1 : 0;
                if (foot != 0)
                {
                    change = _foot != 0 && _foot != foot;
                    _foot = foot;
                    if (change)
                    {
                        SprintChanges++;
                        _lastChange = now;
                    }
                }
            }

            // Prefer the animation in sprint. An audio callback for the same
            // stride can occur several frames later. Silence never creates motion.
            if (!change && (!sound || (sprint && now - _lastChange < 0.55f))) return false;
            if ((sprint || _lastWasSprint) && now - _lastStep <= 0.15f) return false;
            _lastStep = now;
            _lastWasSprint = sprint;
            if (sprint) SprintSteps++;
            return true;
        }
    }
}
