using HarmonyLib;
using DotAgeCoop.UI;
using UnityEngine;

namespace DotAgeCoop.Hooks
{

    [HarmonyPatch(typeof(Input))]
    public static class LobbyInputBlockPatches
    {
        private static bool ShouldBlock(int button)
        {
            if (LobbyOverlay.BlocksGameInput || Sync.HardSyncService.BlocksPlayInput)
                return true;
            if (!Sync.TurnSyncService.BlocksPlayInput && !Sync.GameBootstrapService.BlocksPlayInput)
                return false;

            // Only a left click on a click-to-advance modal can pass the wait.
            // Keep world actions, task prompts and the other mouse buttons gated.
            var prompt = button == 0 ? Sync.DialogueSyncService.VisibleDialogue() : null;
            return prompt == null || !prompt.RequiresClickToAdvance;
        }

        [HarmonyPrefix]
        [HarmonyPatch("GetMouseButton", typeof(int))]
        public static bool GetMouseButtonPrefix(int button, ref bool __result)
        {
            if (!ShouldBlock(button) || button < 0 || button > 2)
                return true;
            __result = false;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch("GetMouseButtonDown", typeof(int))]
        public static bool GetMouseButtonDownPrefix(int button, ref bool __result)
        {
            if (!ShouldBlock(button) || button < 0 || button > 2)
                return true;
            __result = false;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch("GetMouseButtonUp", typeof(int))]
        public static bool GetMouseButtonUpPrefix(int button, ref bool __result)
        {
            if (!ShouldBlock(button) || button < 0 || button > 2)
                return true;
            __result = false;
            return false;
        }
    }
}
