using System;
using System.Reflection;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace BodyCamera
{
    internal static class BodyCamMovement
    {
        internal static ConfigEntry<bool> RememberSpeed, SteadyLean;
        private static Player _player;
        private static MovementContext _context;
        private static WalkSpeedMemory _walk = new();
        private static bool _warned;
        private static int _restoreFrame = -10;
        private static float _restoreSpeed, _restoreMemo;

        internal static void Bind()
        {
            RememberSpeed = ConfigMigration.Bind(Plugin.SecGeneral, "Remember Walk Speed", true,
                "Restore the walk speed selected before sprinting.", null, 83, null, null);
            SteadyLean = ConfigMigration.Bind(Plugin.SecRotation, "Stable Lean Roll", true,
                "Keep the lean while walking and follow the player as they straighten up.", null, 76, null, null);
            RememberSpeed.SettingChanged += (_, _) => _walk = new WalkSpeedMemory();
        }

        private static void Warn(Exception e)
        {
            if (_warned) return;
            _warned = true;
            Plugin.Log.LogWarning("[BodyCamera] Movement controls: " + e);
        }

        private static void Forget()
        {
            _player = null;
            _context = null;
            _restoreFrame = -10;
            _walk = new WalkSpeedMemory();
        }

        internal static void Stop() => Forget();

        private static bool Walking(MovementContext mc)
        {
            var state = mc.CurrentState;
            return state != null && (state.Name == EPlayerState.Idle || state.Name == EPlayerState.Run);
        }

        private static bool Sprint(Player player, MovementContext mc) =>
            player.IsSprintEnabled || mc.IsSprintEnabled || mc.CurrentState?.Name == EPlayerState.Sprint;

        internal static void Tick()
        {
            try
            {
                if (!Plugin.Running) return;
                var player = Singleton<GameWorld>.Instance?.MainPlayer;
                var mc = player != null ? player.MovementContext : null;
                if (mc == null || player.HealthController == null || !player.HealthController.IsAlive)
                {
                    if (_context != null) Forget();
                    return;
                }
                if (!Interop.Same(mc, _context) || !Interop.Same(player, _player))
                {
                    Forget();
                    _player = player;
                    _context = mc;
                }

                bool sprint = Sprint(player, mc);
                if (RememberSpeed.Value &&
                    _walk.Observe(sprint, Walking(mc), mc.CharacterMovementSpeed, player._speedMemo))
                    Restore();
            }
            catch (Exception ex) { Warn(ex); }
        }

        // The game can reset the speed after the input update on the exit frame.
        internal static void OnSpeedReset(MovementContext mc)
        {
            try
            {
                if (!RememberSpeed.Value || !Plugin.Running || _player == null ||
                    !Interop.Same(mc, _context) || !Interop.Same(_player, Singleton<GameWorld>.Instance?.MainPlayer))
                    return;
                if (Sprint(_player, mc) || !Walking(mc)) return;
                if (Time.frameCount - _restoreFrame <= 1)
                    ApplySpeed();
                else if (_walk.Observe(false, true, mc.CharacterMovementSpeed, _player._speedMemo))
                    Restore();
            }
            catch (Exception ex) { Warn(ex); }
        }

        private static void Restore()
        {
            _restoreFrame = Time.frameCount;
            _restoreSpeed = _walk.Speed;
            _restoreMemo = _walk.Memo;
            ApplySpeed();
        }

        private static void ApplySpeed()
        {
            _context.SetCharacterMovementSpeed(_restoreSpeed, false);
            _player._speedMemo = _restoreMemo;
            _player.RaiseChangeSpeedEvent();
            if (Plugin.DebugLogging.Value)
                Plugin.Log.LogInfo($"[BodyCamera] Walk restored requested={_restoreSpeed:0.000} actual={_context.CharacterMovementSpeed:0.000} memo={_restoreMemo:0.000}.");
        }

    }

    internal sealed class BodyCamSpeedResetPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => typeof(MovementContext).GetMethod(
            "ResetSpeedAfterSprint", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PatchPostfix]
        private static void Postfix(MovementContext __instance) => BodyCamMovement.OnSpeedReset(__instance);
    }
}
