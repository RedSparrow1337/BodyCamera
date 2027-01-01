using System;
using System.Reflection;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace BodyCamera
{
    internal static class BodyCamMagCheck
    {
        internal static ConfigEntry<bool> CfgEnabled;
        internal static ConfigEntry<float> CfgLook;

        private const float LookIn = 0.3f;
        private const float LookOut = 0.4f;
        private const float LookMaxDeg = 60f;
        private static float _look;
        private static Vector2 _lookAngles;

        private const float FadeIn = 10f;
        private const float FadeOut = 6f;
        private const float HideTarkovAfter = 1.5f;

        private static int _lastFrame = -1;
        private static bool _checking;

        private static float _requestedAt = -100f;
        private static bool _sawOperation;
        private const float MaxCheckTime = 6f;
        private const float StartGrace = 0.4f;
        private const float FallbackTime = 2.5f;
        private static int _logged;
        private static int _errors;
        private static float _endedAt = -100f;
        private static float _alpha;

        private static Weapon _weapon;
        private static Transform _mag;
        private static Renderer[] _renderers;
        private static Transform _counterAnchor;
        private static Camera _view;
        private static int _viewFrame = -1;
        private static ConfigEntry<float> _offsetX, _offsetY, _offsetZ;
        private static float _nextSearch;

        private static int _count = -1;
        private static int _max = -1;
        internal static string Text = "";
        internal static bool IsEmpty;
        internal static bool IsLow;

        internal static float Alpha { get { return _alpha; } }

        internal static bool Checking { get { return _checking; } }

        internal static void BindConfig()
        {
            CfgEnabled = ConfigMigration.Bind(
                Plugin.SecOverlay, "Show Mag Check Count", true,
                "Exact rounds left next to the magazine when you check it.",
                null, 58, null, null);

            _offsetX = BindOffset("X", -20f, 57);
            _offsetY = BindOffset("Y", 26.5f, 56);
            _offsetZ = BindOffset("Z", -10f, 55);

            CfgLook = ConfigMigration.Bind(
                Plugin.SecWeapon, "Mag Check Look", 0.50f,
                "On a magazine check the camera turns to the top of the magazine (0 = off, 1 = centred).",
                new AcceptableValueRange<float>(0f, 1f), 74, null, null);
        }

        private static ConfigEntry<float> BindOffset(string axis, float mm, int order) =>
            ConfigMigration.Bind(Plugin.SecOverlay, "Mag Count Offset " + axis, mm,
                "Counter offset along the magazine's local " + axis + " axis in millimetres.",
                new AcceptableValueRange<float>(-200f, 200f), order, null, null);

        private static bool LookOn
        {
            get { return CfgLook != null && CfgLook.Value > 0.001f; }
        }

        internal static Vector3 LookOffset(Quaternion camRot, Vector3 camPos)
        {
            TickState();

            float k = CfgLook != null ? Mathf.Clamp01(CfgLook.Value) : 0f;
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);
            bool on = _checking && k > 0.001f && _mag != null;

            _look = Mathf.MoveTowards(_look, on ? 1f : 0f, dt / (on ? LookIn : LookOut));

            if (on)
            {
                Vector3 aim;

                if (!MagTop(camRot * Vector3.up, out aim))
                    aim = _mag.position;

                Vector3 local = Quaternion.Inverse(camRot) * (aim - camPos);

                if (local.z > 0.02f)
                {
                    float yaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
                    float pitch = -Mathf.Atan2(local.y, new Vector2(local.x, local.z).magnitude) * Mathf.Rad2Deg;
                    var goal = new Vector2(
                        Mathf.Clamp(pitch, -LookMaxDeg, LookMaxDeg),
                        Mathf.Clamp(yaw, -LookMaxDeg, LookMaxDeg));

                    _lookAngles = _look <= dt / LookIn + 0.0001f
                        ? goal
                        : Vector2.Lerp(_lookAngles, goal, 1f - Mathf.Exp(-dt / 0.08f));
                }
            }

            if (_look <= 0f)
            {
                _lookAngles = Vector2.zero;
                return Vector3.zero;
            }

            float w = Mathf.SmoothStep(0f, 1f, _look) * k;
            return new Vector3(_lookAngles.x * w, _lookAngles.y * w, 0f);
        }

        internal static bool HideTarkovPanel
        {
            get
            {
                if (CfgEnabled == null || !CfgEnabled.Value || !Plugin.Running)
                    return false;

                float now = Time.unscaledTime;
                return !BodyCamGunCam.Active && _counterAnchor != null && _counterAnchor.gameObject.activeInHierarchy &&
                    Text.Length > 0 && (_checking || now - _requestedAt < StartGrace || now - _endedAt < HideTarkovAfter);
            }
        }

        internal static void OnCheckAmmoRequested()
        {
            _requestedAt = Time.unscaledTime;
            _sawOperation = false;
        }

        internal static void OnCheckAmmoResult(bool started)
        {
            if (!started)
                _requestedAt = -100f;
        }

        internal static void Reset()
        {
            _requestedAt = -100f;
            _sawOperation = false;
            _checking = false;
            _alpha = 0f;
            _weapon = null;
            _mag = null;
            _renderers = null;
            _counterAnchor = null;
            _view = null;
            _viewFrame = -1;
            _count = -1;
            _max = -1;
            Text = "";
            IsEmpty = false;
            IsLow = false;
            _endedAt = -100f;
        }

        private static bool IsCheckingMagazine(Player.FirearmController fc)
        {
            var op = fc.CurrentOperation?.TryCast<Player.FirearmController.UtilityOperation>();

            return op != null && op._utilityOperationType == Player.FirearmController.UtilityOperation.EUtilityType.CheckMagazine;
        }

        internal static void Tick() => TickState();

        private static void TickState()
        {
            int frame = Time.frameCount;

            if (frame == _lastFrame)
                return;

            _lastFrame = frame;

            bool checking = false;
            Player.FirearmController fc = null;

            try
            {
                if (((CfgEnabled != null && CfgEnabled.Value) || LookOn) && Plugin.Running)
                {
                    var player = Singleton<GameWorld>.Instance?.MainPlayer;
                    fc = player != null ? player.HandsController?.TryCast<Player.FirearmController>() : null;

                    float since = Time.unscaledTime - _requestedAt;
                    bool op = fc != null && IsCheckingMagazine(fc);

                    if (op)
                        _sawOperation = true;

                    bool requested = fc != null && since < MaxCheckTime &&
                                     (_sawOperation ? op : since < FallbackTime);

                    if (fc != null && (op || requested))
                    {
                        checking = true;

                        if (!_checking || _weapon != fc.Weapon)
                        {
                            StartCheck(fc);

                            if (Plugin.DebugLogging.Value && _logged < 3)
                            {
                                _logged++;
                                Plugin.Log.LogInfo(
                                    "[BodyCamera] Mag check: operation " +
                                    (fc.CurrentOperation != null ? fc.CurrentOperation.GetIl2CppType().Name : "none") +
                                    ", utility check " + op +
                                    ", magazine model " + (_mag != null ? _mag.name : "not found") +
                                    ", counter=" + (_counterAnchor != null ? _counterAnchor.name : "waiting for magazine visual") + ".");
                            }
                        }

                        // Some weapons attach the visible magazine after CheckAmmo starts.
                        if (CfgEnabled.Value && (_counterAnchor == null || !_counterAnchor.gameObject.activeInHierarchy)
                            && Time.unscaledTime >= _nextSearch)
                            FindCounterAnchor(fc);
                        UpdateCount(fc);
                    }
                }
            }
            catch (Exception ex)
            {
                checking = false;

                if (_errors++ < 3)
                    Plugin.Log.LogWarning("[BodyCamera] Mag check error: " + ex);
            }

            if (_checking && !checking)
                _endedAt = Time.unscaledTime;

            _checking = checking;

            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);
            _alpha = checking && Text.Length > 0 && CfgEnabled != null && CfgEnabled.Value
                ? Mathf.MoveTowards(_alpha, 1f, dt * FadeIn)
                : Mathf.MoveTowards(_alpha, 0f, dt * FadeOut);
        }

        private static void StartCheck(Player.FirearmController fc)
        {
            _weapon = fc.Weapon;
            _mag = null;
            _renderers = null;
            _counterAnchor = null;
            _nextSearch = 0f;
            if (CfgEnabled.Value) FindCounterAnchor(fc);
            // Keep the original bounds only for Mag Check Look.
            _ptsFrame = -1;

            GameObject go = fc.ControllerGameObject;

            if (go != null)
                _mag = FindByName(go.transform, "mod_magazine");

            if (_mag != null)
                _renderers = _mag.GetComponentsInChildren<Renderer>(false);
        }

        private static Transform FindByName(Transform root, string name)
        {
            var queue = new System.Collections.Generic.Queue<Transform>();
            queue.Enqueue(root);

            while (queue.Count > 0)
            {
                Transform t = queue.Dequeue();

                if (t.name == name)
                    return t;

                for (int i = 0; i < t.childCount; i++)
                    queue.Enqueue(t.GetChild(i));
            }

            return null;
        }

        private static void UpdateCount(Player.FirearmController fc)
        {
            Weapon w = fc.Weapon;
            Magazine mag = w != null ? w.GetCurrentMagazine() : null;

            if (mag == null)
            {
                Text = "";
                IsEmpty = false;
                IsLow = false;
                _count = _max = -1;
                return;
            }

            int count = mag.Count;
            int max = mag.MaxCount;

            if (count != _count || max != _max || Text.Length == 0)
            {
                _count = count;
                _max = max;
                Text = count + " / " + max;
            }

            IsEmpty = count <= 0;
            IsLow = !IsEmpty && count * 2 < max;
        }

        private static readonly System.Collections.Generic.List<Vector3> _pts =
            new System.Collections.Generic.List<Vector3>();
        private static int _ptsFrame = -1;
        private const float TopBand = 0.01f;
        private const float MaxSpread = 0.6f;

        private static void MagPoints()
        {
            if (_ptsFrame == Time.frameCount)
                return;

            _ptsFrame = Time.frameCount;
            _pts.Clear();

            if (_renderers == null)
                return;

            for (int r = 0; r < _renderers.Length; r++)
            {
                Renderer rend = _renderers[r];

                if (rend == null || !rend.enabled || !rend.gameObject.activeInHierarchy)
                    continue;

                Bounds b;
                Matrix4x4 m;
                var smr = rend?.TryCast<SkinnedMeshRenderer>();

                if (smr != null)
                {
                    b = smr.localBounds;
                    m = (smr.rootBone != null ? smr.rootBone : smr.transform).localToWorldMatrix;
                }
                else
                {
                    var mf = rend.GetComponent<MeshFilter>();

                    if (mf == null || mf.sharedMesh == null)
                        continue;

                    b = mf.sharedMesh.bounds;
                    m = rend.transform.localToWorldMatrix;
                }

                Vector3 c = b.center, e = b.extents;

                for (int i = 0; i < 8; i++)
                {
                    _pts.Add(m.MultiplyPoint3x4(c + new Vector3(
                        (i & 1) != 0 ? e.x : -e.x,
                        (i & 2) != 0 ? e.y : -e.y,
                        (i & 4) != 0 ? e.z : -e.z)));
                }
            }

            if (_pts.Count > 0)
            {
                Bounds all = new Bounds(_pts[0], Vector3.zero);

                for (int i = 1; i < _pts.Count; i++)
                    all.Encapsulate(_pts[i]);

                if (all.size.magnitude > MaxSpread)
                    _pts.Clear();
            }
        }

        private static bool MagTop(Vector3 up, out Vector3 top)
        {
            top = Vector3.zero;
            MagPoints();

            if (_pts.Count == 0)
                return false;

            float best = float.NegativeInfinity;

            for (int i = 0; i < _pts.Count; i++)
                best = Mathf.Max(best, Vector3.Dot(_pts[i], up));

            float sum = 0f;

            for (int i = 0; i < _pts.Count; i++)
            {
                float wgt = 1f - (best - Vector3.Dot(_pts[i], up)) / TopBand;

                if (wgt > 0f)
                {
                    top += _pts[i] * wgt;
                    sum += wgt;
                }
            }

            if (sum <= 0f)
                return false;

            top /= sum;
            return true;
        }

        private static void FindCounterAnchor(Player.FirearmController fc)
        {
            _nextSearch = Time.unscaledTime + 0.1f;
            var root = fc.GunBaseTransform;
            var visual = root != null
                ? root.GetComponentInChildren(typeof(MagazineInHandsVisualController), false)
                : null;
            _counterAnchor = visual != null ? visual.transform : null;
            if (Plugin.DebugLogging.Value && _counterAnchor != null)
                Plugin.Log.LogInfo($"[BodyCamera] Magazine counter bound to {_counterAnchor.name}, local mm=({_offsetX.Value}, {_offsetY.Value}, {_offsetZ.Value}).");
        }

        internal static void SetView(Camera camera)
        {
            _view = camera;
            _viewFrame = Time.frameCount;
        }

        // Recompute from the live magazine after the view and hand animations.
        // Project the anchor only. The existing overlay stays upright at a fixed size.
        internal static bool TryGetCounterPosition(out Vector2 point)
        {
            point = default;
            var mag = _counterAnchor;
            if (_viewFrame != Time.frameCount || _view == null || mag == null ||
                !mag.gameObject.activeInHierarchy) return false;

            Vector3 world = mag.position
                + mag.right * (_offsetX.Value * 0.001f)
                + mag.up * (_offsetY.Value * 0.001f)
                + mag.forward * (_offsetZ.Value * 0.001f);
            Vector3 v = _view.WorldToViewportPoint(world);
            if (!(v.z > 0.01f) || !float.IsFinite(v.x) || !float.IsFinite(v.y) ||
                v.x < 0f || v.x > 1f || v.y < 0f || v.y > 1f) return false;
            point = new Vector2(v.x * Screen.width, (1f - v.y) * Screen.height);
            return true;
        }
    }

    internal sealed class BodyCamCheckAmmoPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return typeof(Player.FirearmController).GetMethod(
                "CheckAmmo",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                Type.EmptyTypes,
                null);
        }

        [PatchPrefix]
        private static void Prefix(Player.FirearmController __instance)
        {
            try
            {
                var player = Singleton<GameWorld>.Instance?.MainPlayer;

                if (player != null && Interop.Same(player.HandsController, __instance))
                    BodyCamMagCheck.OnCheckAmmoRequested();
            }
            catch
            {
            }
        }

        [PatchPostfix]
        private static void Postfix(Player.FirearmController __instance, bool __result)
        {
            try
            {
                var player = Singleton<GameWorld>.Instance?.MainPlayer;

                if (player != null && Interop.Same(player.HandsController, __instance))
                    BodyCamMagCheck.OnCheckAmmoResult(__result);
            }
            catch
            {
            }
        }
    }

    internal sealed class BodyCamAmmoPanelPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return typeof(EFT.UI.AmmoCountPanel).GetMethod(
                "Show",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[] { typeof(string), typeof(string) },
                null);
        }

        [PatchPrefix]
        private static bool Prefix()
        {
            try
            {
                BodyCamMagCheck.Tick();
                return !BodyCamMagCheck.HideTarkovPanel;
            }
            catch
            {
                return true;
            }
        }
    }
}
