using Comfort.Common;
using EFT;
using EFT.CameraControl;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace BodyCamera
{
    internal static class Interop
    {
        internal static readonly System.Type Fika = System.Type.GetType("Fika.Core.Main.Utils.FikaBackendUtils, Fika.Core");
        internal static bool Headless => Fika?.GetProperty("IsHeadless",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static)?.GetValue(null) is true;

        // Several managed wrappers can refer to the same IL2CPP instance.
        internal static bool Same(object a, object b) =>
            ReferenceEquals(a, b) || (a is Il2CppObjectBase x && b is Il2CppObjectBase y && x.Pointer == y.Pointer);

        internal static bool IsLocal(PlayerCameraController controller)
        {
            if (controller == null || controller.IsInSpectatorCamera)
                return false;
            var player = controller.Player;
            return player != null && player.IsYourPlayer && Same(player, Singleton<GameWorld>.Instance?.MainPlayer);
        }

        internal static int SceneMask => LayersMaskController.HighPolyWithTerrainMask.value;
        internal static int HitMask => LayersMaskController.HitColliderMask.value;
    }
}
