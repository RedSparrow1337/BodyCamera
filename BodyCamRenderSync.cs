using System;
using System.Reflection;
using EFT.CameraControl;
using RenderStackStructure.Core;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace BodyCamera
{
    // One world-space pose for both RenderStack's visibility tests and the final FPS camera.
    // No edits to the optic, presenter, UI, spectator or weapon cameras.
    internal static class BodyCamRenderSync
    {
        private static BodyCamState _state;
        private static Camera _camera;
        private static bool _restoreOcclusion;
        private static bool _matrixUnavailable, _occlusionUnavailable, _warned;
        private static float _nextReport;

        internal static void Begin(BodyCamState state, Camera camera)
        {
            _state = state;
            _camera = camera;
            Apply(camera, "local pose");
        }

        internal static void EndFrame()
        {
            try
            {
                if (_restoreOcclusion && _camera != null)
                    _camera.useOcclusionCulling = true;
            }
            catch (Exception ex) { Warn(ex); }
            finally
            {
                _restoreOcclusion = false;
                _state = null;
                _camera = null;
            }
        }

        internal static void ApplyCurrent(string stage)
        {
            if (_state != null) Apply(_camera, stage);
        }

        private static bool Matches(Camera camera) =>
            _state != null && _state.Active && _state.RenderFrame == Time.frameCount &&
            camera != null && camera == _camera && _state.CameraTransform == camera.transform &&
            Plugin.Running && !BodyCamGunCam.Active && Interop.IsLocal(_state.Controller);

        internal static void Apply(Camera camera, string stage)
        {
            try
            {
                if (!Matches(camera)) return;
                var state = _state;
                bool third = state.ThirdBlend > 0.001f;
                var view = state.CameraTransform;
                var delta = (view.position - state.CurrentPosition).sqrMagnitude;
                bool changed = delta > 0.000001f || Quaternion.Angle(view.rotation, state.RenderRotation) > 0.01f;
                if (changed)
                {
                    view.SetPositionAndRotation(state.CurrentPosition, state.RenderRotation);
                    if (!state.LoggedCorrection && Plugin.DebugLogging.Value)
                    {
                        state.LoggedCorrection = true;
                        Plugin.Log.LogInfo($"[BodyCamera] Pose corrected (third={third}) at {stage}, shift={Mathf.Sqrt(delta):0.000} m.");
                    }
                }

                // Recompute the view/frustum from the new Transform. Keep the game's
                // projection (including FOV, scope settings and temporal jitter).
                if (!_matrixUnavailable && (changed || (third && (stage == "local pose" || stage == "RenderStack cull"))))
                {
                    try
                    {
                        camera.ResetWorldToCameraMatrix();
                        camera.ResetCullingMatrix();
                    }
                    catch (Exception ex)
                    {
                        _matrixUnavailable = true;
                        Plugin.Log.LogWarning("[BodyCamera] Cannot refresh camera matrices: " + ex.Message);
                    }
                }

                // The FPS camera may have an occlusion result for the eye position.
                // Bypass that pass only for this shoulder view until end of frame.
                if (third && !_occlusionUnavailable)
                {
                    try
                    {
                        if (camera.useOcclusionCulling)
                        {
                            camera.useOcclusionCulling = false;
                            _restoreOcclusion = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        _occlusionUnavailable = true;
                        Plugin.Log.LogWarning("[BodyCamera] Camera occlusion override unavailable: " + ex.Message);
                    }
                }
            }
            catch (Exception ex) { Warn(ex); }
        }

        internal static void OnRenderer(CameraRenderer renderer, bool finished)
        {
            if (_state == null) return;
            try
            {
                var camera = renderer.Camera;
                if (!finished)
                {
                    Apply(camera, "RenderStack renderer");
                    return;
                }
                if (!Plugin.DebugLogging.Value || Time.unscaledTime < _nextReport || !Matches(camera))
                    return;
                var buffer = renderer.CameraData;
                if (buffer == null) return;
                _nextReport = Time.unscaledTime + 3f;
                float error = (buffer.Position - _state.CurrentPosition).magnitude;
                Plugin.Log.LogInfo($"[BodyCamera] RenderStack third={_state.ThirdBlend > 0.001f} position error={error:0.000} m, frame={Time.frameCount}.");
            }
            catch (Exception ex) { Warn(ex); }
        }

        private static void Warn(Exception ex)
        {
            if (_warned) return;
            _warned = true;
            Plugin.Log.LogWarning("[BodyCamera] Camera synchronization: " + ex);
        }
    }

    internal sealed class BodyCamCinemachinePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => typeof(CameraManagerRs).GetMethod(
            "OnCinemachineCameraUpdated", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PatchPrefix]
        private static void Prefix() => BodyCamRenderSync.ApplyCurrent("Cinemachine");
    }

    internal sealed class BodyCamRenderStackPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => typeof(RenderStack).GetMethod(
            "LateUpdate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PatchPrefix]
        private static void Prefix() => BodyCamRenderSync.ApplyCurrent("RenderStack late update");
    }

    internal sealed class BodyCamRenderCullPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => typeof(RenderStack).GetMethod(
            "OnCameraPreCull", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PatchPrefix]
        private static void Prefix(Camera __0) => BodyCamRenderSync.Apply(__0, "RenderStack cull");
    }

    // CameraConstantBuffer.Update is inlined into Render in EFT 48982.
    internal sealed class BodyCamCameraDataPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => typeof(CameraRenderer).GetMethod(
            "Render", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PatchPrefix]
        private static void Prefix(CameraRenderer __instance) => BodyCamRenderSync.OnRenderer(__instance, false);

        [PatchPostfix]
        private static void Postfix(CameraRenderer __instance) => BodyCamRenderSync.OnRenderer(__instance, true);
    }
}
