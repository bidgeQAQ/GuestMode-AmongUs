using HarmonyLib;
using UnityEngine;

namespace GuestMode
{
    /// <summary>
    /// Vanilla ordering bug in FilterPopUp:
    /// CloseCo() calls gameObject.SetActive(false), Unity then runs OnDisable,
    /// ControllerManager.CloseOverlayMenu(name) fires the buttons' mouse-out events and one
    /// of them calls SetTooltipModes -> SetTooltip, which starts a coroutine on the now
    /// inactive popup:
    /// "Coroutine couldn't be started because the the game object 'FilterPopup' is inactive!".
    /// Tooltip updates are invisible while the popup is inactive, so skip them.
    /// </summary>
    [HarmonyPatch(typeof(FilterPopUp), nameof(FilterPopUp.SetTooltip))]
    internal static class FilterPopUpSetTooltipPatch
    {
        public static bool Prefix(FilterPopUp __instance)
        {
            return __instance != null && __instance.gameObject.activeInHierarchy;
        }
    }
}
