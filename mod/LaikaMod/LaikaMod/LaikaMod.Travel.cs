using HarmonyLib;
using Laika.Map;
using Laika.Persistence;
using Laika.UI;
using Laika.UI.InGame.Map;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

public partial class LaikaMod
{
    // Both tap and hold call this. Map setup, fast travel and the default Camp
    // destination don't count as interacting with a shrine.
    [HarmonyPatch(typeof(AdvancedCheckpoint), "TryUnlockTeleport")]
    private static class CheckShrine
    {
        static void Postfix(AdvancedCheckpoint __instance)
        {
            APLocationDefinition location;
            if (SessionState == null || !SessionState.APEnabled || !WorldOptions.TeleportShrineChecks ||
                !TryGetLocationDefinition(__instance.TeleportID, out location) || location.Category != "Shrine" ||
                AlreadyEarned(location) || !__instance.HasTeleportUnlocked()) return;
            TrySendLocationCheck(location, "Shrine interaction", false);
        }
    }

    private static readonly FieldInfo mapTeleportMode = AccessTools.Field(typeof(MapController), "teleportMode");
    private static readonly MethodInfo openTravelPopup = AccessTools.Method(typeof(MapView), "OpenTeleportPopup");
    private static MapController navigationMap;

    private static bool CanTravelTo(string id)
    {
        if (SessionState == null || !SessionState.APEnabled || !WorldOptions.TeleportAnywhere ||
            string.IsNullOrEmpty(id)) return false;
        var progression = MonoSingleton<ProgressionManager>.Instance;
        return progression != null && progression.LocalSaveData != null &&
            progression.ProgressionData != null && progression.ProgressionData.HasTeleport(id);
    }

    [HarmonyPatch(typeof(MapController), "SetUp")]
    private static class AddTravelDestinations
    {
        static void Prefix(MapController __instance)
        {
            if (navigationMap == __instance) navigationMap = null;
        }

        static void Postfix(MapController __instance, object data, GameObject ___teleportsParent)
        {
            if (data != null || SessionState == null || !SessionState.APEnabled ||
                !WorldOptions.TeleportAnywhere || mapTeleportMode == null || openTravelPopup == null) return;

            navigationMap = __instance;
            foreach (var marker in ___teleportsParent.GetComponentsInChildren<MapTeleportMarker>(true))
            {
                if (!marker.gameObject.activeSelf || !CanTravelTo(marker.TeleportID)) continue;
                marker.SetNavigationGroup(__instance, __instance.Items.Count);
                __instance.Items.Add(marker);
            }
        }
    }

    // SetUp first deselects the old marker. Keep the fixed shrine objects
    // out of the pool when the rest of the navigation list gets recycled.
    [HarmonyPatch(typeof(MapController), "ClearItems")]
    private static class DetachShrines
    {
        static void Prefix(MapController __instance)
        {
            if (WorldOptions != null && WorldOptions.TeleportAnywhere &&
                SessionState != null && SessionState.APEnabled)
                __instance.Items.RemoveAll(marker => marker is MapTeleportMarker);
        }
    }

    // I only switch Select to travel while a discovered shrine is highlighted.
    // The rest of the ordinary map keeps its add/delete marker controls.
    [HarmonyPatch(typeof(MapTeleportMarker), "SetHighlighted")]
    private static class TravelSelection
    {
        static void Postfix(MapTeleportMarker __instance, bool highlight, GameObject ___teleportButton,
            TextMeshProUGUI ___teleportName, AdvancedCheckpoint ___openedFrom)
        {
            if (navigationMap == null || ___openedFrom != null || !navigationMap.Items.Contains(__instance)) return;
            bool selected = highlight && CanTravelTo(__instance.TeleportID);
            mapTeleportMode.SetValue(navigationMap, selected);
            ___teleportButton.SetActive(selected);
            ___teleportName.enabled = selected;
        }
    }

    // The original mouse handler starts panning when DetectMarker misses,
    // but only keyboard movement clears the old highlighted index. Wait for
    // that pan so clicks on another marker or the teleport prompt still work.
    [HarmonyPatch(typeof(MapController), "OnPointerDown")]
    private static class DeselectTravelDestination
    {
        static void Prefix(MapController __instance, PointerEventData pointerEventData,
            bool ___movingToMousePos, out MapTeleportMarker __state)
        {
            __state = null;
            if (__instance != navigationMap || ___movingToMousePos ||
                pointerEventData.button != PointerEventData.InputButton.Left) return;
            int index = __instance.HighlightedItemIdx;
            if (index < 0 || index >= __instance.Items.Count) return;
            var marker = __instance.Items[index] as MapTeleportMarker;
            var hit = pointerEventData.pointerCurrentRaycast.gameObject;
            if (marker != null && (hit == null || !hit.transform.IsChildOf(marker.transform)))
                __state = marker;
        }

        static void Postfix(MapController __instance, MapTeleportMarker __state, bool ___movingToMousePos,
            ref int ___highlightedItemIdx)
        {
            if (__state == null || !___movingToMousePos || ___highlightedItemIdx < 0 ||
                ___highlightedItemIdx >= __instance.Items.Count || __instance.Items[___highlightedItemIdx] != __state)
                return;
            __state.SetHighlighted(false);
            ___highlightedItemIdx = -1;
        }
    }

    [HarmonyPatch(typeof(MapView), "OnMarkerSelected")]
    private static class TravelFromMap
    {
        static bool Prefix(MapController ___controller, MapView __instance, NavigableItem item)
        {
            if (navigationMap == null || ___controller != navigationMap) return true;
            var marker = item as MapTeleportMarker;
            if (marker == null || !CanTravelTo(marker.TeleportID)) return false;

            var destination = Singleton<TeleportsDataLoader>.Instance.FindTeleport(marker.TeleportID);
            if (destination == null) return false;
            bool free = CompletedFlag("G_FREE_TELEPORTS_UNLOCKED");
            LogInfo($"Travel from map to {marker.TeleportID}. " +
                (free ? "Maya's pendant covers the cost." : "Checking candle at confirmation."));
            if (free)
            {
                MonoSingleton<NavOptionsManager>.Instance.SetUpOptions(null, TextAnchor.MiddleRight);
                MonoSingleton<SceneLoader>.Instance.TeleportTo(destination.SceneID, destination.CheckpointID, true);
            }
            else
            {
                // Vanilla checks for the candle twice and consumes it only on confirmation.
                openTravelPopup.Invoke(__instance, new object[] { destination });
            }
            return false;
        }
    }
}
