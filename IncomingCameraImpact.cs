using System;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Spring = EFT.Animations.Spring;

namespace BodyCamera
{
    // Restrict changes to one synchronous incoming hit on the local player.
    // No frame-wide suppression: firing on the same frame keeps its own recoil.
    internal sealed class IncomingCameraImpact
    {
        [ThreadStatic] private static IncomingCameraImpact _active;
        private static int _logged;
        private static bool _warned;
        private readonly ForceEffector _force;
        private readonly CameraSpring _rotation, _position;
        private readonly string _entry;
        private readonly int _frame;
        private int _calls;

        private IncomingCameraImpact(Player player, string entry)
        {
            _entry = entry;
            _frame = Time.frameCount;
            var animation = player.ProceduralWeaponAnimation;
            _force = animation?.ForceReact;
            var springs = animation?.HandsContainer;
            _rotation = new CameraSpring(_force?.CameraRotationSpring ?? springs?.CameraRotation);
            _position = new CameraSpring(_force?.CameraPositionSpring ?? springs?.CameraPosition);
        }

        internal static IncomingCameraImpact Begin(Player player, string entry)
        {
            try
            {
                if (!Plugin.Running || !Plugin.DisableGameHitShake.Value || player == null ||
                    !Interop.Same(player, Singleton<GameWorld>.Instance?.MainPlayer)) return null;
                // ShotReactions can execute inside ApplyShot or separately.
                if (_active != null && _active._frame == Time.frameCount) return null;
                return _active = new IncomingCameraImpact(player, entry);
            }
            catch (Exception ex) { Warn(ex); return null; }
        }

        internal static void Filter(ForceEffector effector, ref float camera)
        {
            var hit = _active;
            if (hit == null || effector == null || hit._frame != Time.frameCount ||
                !Interop.Same(hit._force, effector)) return;
            hit._calls++;
            camera = 0f;
        }

        internal void Finish()
        {
            if (!ReferenceEquals(_active, this)) return;
            _active = null;
            try
            {
                if (_frame != Time.frameCount) return;
                // Inlined calls and direct spring impulses bypass AddForce hooks.
                // Restore only the camera changes made inside this hit, never
                // clear a spring or touch the player's aim, hands or health.
                bool rotation = _rotation.RestoreChanges();
                bool position = _position.RestoreChanges();
                if (Plugin.DebugLogging.Value && _logged++ < 15)
                    Plugin.Log.LogInfo($"[BodyCamera] EFT hit camera {_entry}: force calls={_calls}, restored rotation={rotation}, position={position}, frame={_frame}.");
            }
            catch (Exception ex) { Warn(ex); }
        }

        private static void Warn(Exception ex)
        {
            if (_warned) return;
            _warned = true;
            Plugin.Log.LogWarning("[BodyCamera] EFT hit camera: " + ex.Message);
        }

        private readonly struct CameraSpring
        {
            private readonly Spring _spring;
            private readonly Vector3 _current, _velocity, _force, _limitless;

            internal CameraSpring(Spring spring)
            {
                _spring = spring;
                if (spring == null) return;
                _current = spring.Current;
                _velocity = spring.Velocity;
                _force = spring.ForceAccumulator;
                _limitless = spring.ForceAccumulatorLimitless;
            }

            internal bool RestoreChanges()
            {
                if (_spring == null) return false;
                bool changed = false;
                if (_spring.Current != _current) { _spring.Current = _current; changed = true; }
                if (_spring.Velocity != _velocity) { _spring.Velocity = _velocity; changed = true; }
                if (_spring.ForceAccumulator != _force) { _spring.ForceAccumulator = _force; changed = true; }
                if (_spring.ForceAccumulatorLimitless != _limitless)
                {
                    _spring.ForceAccumulatorLimitless = _limitless;
                    changed = true;
                }
                return changed;
            }
        }
    }

    internal sealed class IncomingReactionPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => typeof(Player).GetMethod(
            "ShotReactions", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PatchPrefix]
        private static void Prefix(Player __instance, DamageInfo __0, out IncomingCameraImpact __state)
        {
            __state = null;
            if (__0.DamageType is EDamageType.Bullet or EDamageType.Sniper or EDamageType.Melee
                or EDamageType.Blunt or EDamageType.Btr)
                __state = IncomingCameraImpact.Begin(__instance, "ShotReactions");
        }

        [PatchFinalizer]
        private static void Finalizer(IncomingCameraImpact __state) => __state?.Finish();
    }

    internal sealed class DirectedHitForcePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => typeof(ForceEffector).GetMethod(
            "AddForce", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, new[] { typeof(Vector3), typeof(float), typeof(float), typeof(float) }, null);

        [PatchPrefix]
        private static void Prefix(ForceEffector __instance, ref float __3) =>
            IncomingCameraImpact.Filter(__instance, ref __3);
    }

    internal sealed class HitForcePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => typeof(ForceEffector).GetMethod(
            "AddForce", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, new[] { typeof(float), typeof(float), typeof(float) }, null);

        [PatchPrefix]
        private static void Prefix(ForceEffector __instance, ref float __2) =>
            IncomingCameraImpact.Filter(__instance, ref __2);
    }
}
