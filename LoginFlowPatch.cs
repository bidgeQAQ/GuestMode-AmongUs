using HarmonyLib;

namespace GuestMode
{
    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.Awake))]
    internal static class GuestEosAwakePatch
    {
        public static void Postfix()
        {
            LoginFlow.OnEosReady();
        }
    }

    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.InitializePlatformInterface))]
    internal static class GuestPlatformInitPatch
    {
        public static void Postfix()
        {
            LoginFlow.OnEosReady();
        }
    }

    /// <summary>Fallback watchdog: if the platform login is not usable, use the device account.</summary>
    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.Update))]
    internal static class GuestEosUpdatePatch
    {
        public static void Postfix()
        {
            LoginFlow.Tick();
        }
    }

    /// <summary>
    /// The official token getter dereferences the EOS platform/session and throws when the
    /// player file still claims TempAccount without a real session. Return an empty token
    /// instead so the matchmaker reports a clean "not logged in" state.
    /// </summary>
    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.UserIDToken), MethodType.Getter)]
    internal static class GuestUserIdTokenGuardPatch
    {
        [HarmonyPriority(Priority.First)]
        public static bool Prefix(EOSManager __instance, ref string __result)
        {
            if (!LoginFlow.Enabled || !LoginFlow.ShouldSuppressToken(__instance))
                return true;

            __result = string.Empty;
            return false;
        }
    }

    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.DeviceIDUserIDToken), MethodType.Getter)]
    internal static class GuestDeviceIdUserIdTokenGuardPatch
    {
        [HarmonyPriority(Priority.First)]
        public static bool Prefix(EOSManager __instance, ref string __result)
        {
            if (!LoginFlow.Enabled || !LoginFlow.ShouldSuppressToken(__instance))
                return true;

            __result = string.Empty;
            return false;
        }
    }

    [HarmonyPatch(typeof(AccountManager), "OnSceneLoaded")]
    internal static class GuestAccountManagerSceneLoadedPatch
    {
        public static void Postfix()
        {
            LoginFlow.OnEosReady();
        }
    }

    [HarmonyPatch(typeof(MainMenuManager), nameof(MainMenuManager.Start))]
    internal static class GuestMainMenuStartPatch
    {
        public static void Postfix()
        {
            LoginFlow.OnEosReady();
        }
    }

    [HarmonyPatch(typeof(MainMenuManager), nameof(MainMenuManager.OpenGameModeMenu))]
    internal static class GuestOpenGameModeMenuPatch
    {
        public static void Postfix()
        {
            LoginFlow.OnPlayClicked();
        }
    }

    /// <summary>Promote the account the moment the official device login finishes.</summary>
    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.EndFinalPartsOfLoginFlowTempAccount))]
    internal static class GuestTempAccountFlowDonePatch
    {
        public static void Postfix()
        {
            LoginFlow.OnEosReady();
        }
    }

    /// <summary>Keep the create/join gate from rejecting a signed-in device account.</summary>
    [HarmonyPatch(typeof(AccountManager), nameof(AccountManager.CanPlayOnline))]
    internal static class GuestCanPlayOnlinePatch
    {
        public static void Postfix(ref bool __result)
        {
            if (!LoginFlow.GuestUiActive)
                return;

            LoginFlow.LogEarlyGate("AccountManager.CanPlayOnline");
            __result = true;
        }
    }

    /// <summary>A late timeout must not wipe a session that already signed in.</summary>
    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.ContinueInOfflineMode))]
    internal static class GuestKeepSessionPatch
    {
        public static bool Prefix()
        {
            return !LoginFlow.Enabled || !LoginFlow.HasSession;
        }
    }

    /// <summary>
    /// Other mods (e.g. debug builds of role mods) can call IsAllowedOnline(false) and leave
    /// the Play-Online button disabled. Run last among prefixes and keep it enabled while
    /// LoginFlow owns the account UI.
    /// </summary>
    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.IsAllowedOnline))]
    internal static class GuestIsAllowedOnlinePatch
    {
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(ref bool canOnline)
        {
            if (!LoginFlow.GuestUiActive)
                return;

            canOnline = true;
        }
    }

    /// <summary>
    /// Vanilla safety net: the EOS inventory callback can run before HatManager.Initialize()
    /// has populated allHats, and CheckEquipped() then throws ArgumentNullException(source)
    /// from Linq.FirstOrDefault. Skip the cosmetic validation until the catalog exists.
    /// </summary>
    [HarmonyPatch(typeof(InventoryManager), nameof(InventoryManager.CheckEquipped))]
    internal static class GuestInventoryCheckPatch
    {
        public static bool Prefix()
        {
            if (!LoginFlow.Enabled || LoginFlow.CosmeticsReady())
                return true;

            LoginFlow.LogDeferredCosmeticCheck();
            return false;
        }
    }

    /// <summary>Device accounts have no usable friends list; hide it instead of querying EOS.</summary>
    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.IsFriendsListAllowed))]
    internal static class GuestFriendsListPatch
    {
        public static void Postfix(ref bool __result)
        {
            if (!LoginFlow.GuestUiActive)
                return;

            __result = false;
        }
    }

    /// <summary>
    /// The free-chat button is checked before the device login finishes (e.g. when the
    /// create-game screen is opened immediately after launch), so answer true even when
    /// no session exists yet. This is a local gate only.
    /// </summary>
    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.IsFreechatAllowed))]
    internal static class GuestFreeChatAllowedPatch
    {
        public static void Postfix(ref bool __result)
        {
            if (!LoginFlow.GuestUiActive)
                return;

            LoginFlow.LogEarlyGate("EOSManager.IsFreechatAllowed");
            __result = true;
        }
    }

    [HarmonyPatch(typeof(EOSManager), nameof(EOSManager.IsMinorOrWaiting))]
    internal static class GuestIsMinorOrWaitingPatch
    {
        public static void Postfix(ref bool __result)
        {
            if (!LoginFlow.GuestUiActive)
                return;

            __result = false;
        }
    }

    [HarmonyPatch(typeof(AccountManager), nameof(AccountManager.CanMinorSetCustomDisplayName))]
    internal static class GuestCustomDisplayNamePatch
    {
        public static void Postfix(ref bool __result)
        {
            if (!LoginFlow.GuestUiActive)
                return;

            LoginFlow.LogEarlyGate("AccountManager.CanMinorSetCustomDisplayName");
            __result = true;
        }
    }

    /// <summary>
    /// The create-game screen keeps a warning label for unverified free-chat permission.
    /// Even when the local gate passes, hide any stale warning so the lobby UI is clean.
    /// </summary>
    [HarmonyPatch(typeof(CreateGameOptions), "CheckChatType")]
    internal static class GuestChatTypeWarningPatch
    {
        public static void Postfix(CreateGameOptions __instance)
        {
            if (!LoginFlow.GuestUiActive)
                return;

            try
            {
                if (__instance.chatWarningText != null)
                    __instance.chatWarningText.gameObject.SetActive(false);
            }
            catch
            {
                // UI object may not be assigned yet; nothing else to do.
            }
        }
    }
}
