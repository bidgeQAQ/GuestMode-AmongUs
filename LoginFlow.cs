using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using AmongUs.Data;
using HarmonyLib;
using InnerNet;
using UnityEngine;

namespace GuestMode
{
    /// <summary>
    /// Signs the game in with the normal platform account (Steam/Epic) when one is
    /// available, and falls back to an EOS device (guest) account when no platform
    /// login can be used.
    ///
    /// The EOS platform is left fully initialised: the official client only allows
    /// online play when the platform interface exists and an account is signed in.
    ///
    /// Old versions of this mod forced LoginStatus to TempAccount and saved that state
    /// without an actual EOS session, which made EOSManager.UserIDToken throw inside
    /// the matchmaker. Stale states are repaired on startup.
    /// </summary>
    internal static class LoginFlow
    {
        private const string ConfigSection = "LoginFlow";

        private static bool? _enabled;
        private static bool _promoted;
        private static bool _loginStarted;
        private static float _loginStartedAt = -999f;
        private static float _bootAt = -1f;
        private static bool _guestFallbackStarted;
        private static float _guestFallbackAt = -999f;
        private static bool _onlineApplied;
        private static bool _announced;
        private static bool _platformInitRequested;
        private static bool _conflictsLogged;
        private static bool _promoteLogged;
        private static float _promoteReassertAt = -999f;
        private static readonly HashSet<string> _earlyGates = new();

        internal static bool Enabled
        {
            get
            {
                if (_enabled.HasValue)
                    return _enabled.Value;

                bool value = true;
                try
                {
                    value = GuestModePlugin.Instance.Config
                        .Bind(ConfigSection, "Enabled", true,
                            "Use the normal Steam/Epic login when available, otherwise sign in with an EOS device (guest) account.")
                        .Value;
                }
                catch
                {
                    // Config is unavailable during very early startup; keep the feature on.
                }

                _enabled = value;
                return value;
            }
        }

        /// <summary>True once the device account was promoted to the local online state.</summary>
        internal static bool Promoted => _promoted;

        /// <summary>True while the device guest path is (or will be) in use.</summary>
        internal static bool GuestUiActive
        {
            get
            {
                if (!Enabled)
                    return false;

                if (_promoted)
                    return true;

                // Before the platform login finishes the status is Offline; guest UI gates
                // must already pass then, otherwise the create-game screen shows warnings.
                try
                {
                    return DataManager.Player.Account.LoginStatus != EOSManager.AccountLoginStatus.LoggedIn;
                }
                catch
                {
                    return true;
                }
            }
        }

        /// <summary>True while the EOS session has a real product user id.</summary>
        internal static bool HasSession
        {
            get
            {
                try
                {
                    return DestroyableSingleton<EOSManager>.InstanceExists
                           && !string.IsNullOrEmpty(SafeProductUserId(DestroyableSingleton<EOSManager>.Instance));
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// True once HatManager.Initialize() has populated allHats. Starting the EOS device
        /// login before that makes the inventory callback call CheckEquipped() with a null
        /// hat catalog and throw ArgumentNullException(source) inside EOSManager.Update.
        /// </summary>
        internal static bool CosmeticsReady()
        {
            try
            {
                if (!DestroyableSingleton<HatManager>.InstanceExists)
                    return false;

                HatManager hats = DestroyableSingleton<HatManager>.Instance;
                return hats != null && hats.allHats != null;
            }
            catch
            {
                return false;
            }
        }

        private static bool _deferredCosmeticLogged;

        internal static void LogDeferredCosmeticCheck()
        {
            if (_deferredCosmeticLogged)
                return;

            _deferredCosmeticLogged = true;
            GuestModePlugin.Instance?.Log?.LogInfo(
                "LoginFlow: deferred the cosmetic check until HatManager has loaded its catalog.");
        }

        /// <summary>Diagnostic: record when a cosmetic gate is consulted before login finished.</summary>
        internal static void LogEarlyGate(string gate)
        {
            if (!Enabled || HasSession)
                return;

            lock (_earlyGates)
            {
                if (!_earlyGates.Add(gate))
                    return;
            }

            GuestModePlugin.Instance?.Log?.LogInfo(
                $"LoginFlow: {gate} was checked before the device login finished; the local gate now always passes.");
        }

        /// <summary>Called from every point where the EOS manager may have just become available.</summary>
        internal static void OnEosReady()
        {
            if (!Enabled)
                return;

            try
            {
                if (!DestroyableSingleton<EOSManager>.InstanceExists)
                    return;

                EOSManager eos = DestroyableSingleton<EOSManager>.Instance;
                if (eos == null)
                    return;

                Run(LogPatchConflictsOnce, "LogPatchConflicts");
                Run(() => RepairStaleGuestState(eos), "RepairStaleGuestState");
                Run(() => MarkLoginFlowFinished(eos), "MarkLoginFlowFinished");
                Run(() => HideLoginOverlays(eos), "HideLoginOverlays");

                if (!PlatformReady(eos))
                {
                    Run(() => RequestPlatformInitialization(eos), "RequestPlatformInitialization");
                    return;
                }

                Run(() => StartPreferredLogin(eos), "StartPreferredLogin");
                Run(() => SyncGuestState(eos), "SyncGuestState");
            }
            catch (Exception ex)
            {
                Warn("OnEosReady", ex);
            }
        }

        /// <summary>Per-frame fallback watchdog (called from EOSManager.Update).</summary>
        internal static void Tick()
        {
            if (!Enabled)
                return;

            if (!DestroyableSingleton<EOSManager>.InstanceExists)
                return;

            EOSManager eos = DestroyableSingleton<EOSManager>.Instance;
            if (eos == null || !PlatformReady(eos))
                return;

            // If another mod resets the account after we promoted it, put it back.
            if (HasSession)
            {
                EnsurePromoted(eos);
                return;
            }

            if (!_loginStarted)
            {
                // Wait for the hat catalog: the device login completes instantly and its
                // inventory callback runs CheckEquipped() before the main menu built allHats.
                if (!CosmeticsReady())
                {
                    if (_bootAt < 0f)
                        _bootAt = Time.unscaledTime;
                    if (Time.unscaledTime - _bootAt < 20f)
                        return;
                }

                OnEosReady();
                return;
            }

            EOSManager.AccountLoginStatus status = DataManager.Player.Account.LoginStatus;
            float waited = Time.unscaledTime - _loginStartedAt;

            // No Steam client: there is no platform account to try, so go straight to the
            // device guest account. With Steam, give the platform login a few seconds first.
            float fallbackDelay = SteamAvailable() ? 10f : 2f;

            if (waited >= fallbackDelay &&
                (status == EOSManager.AccountLoginStatus.Offline ||
                 status == EOSManager.AccountLoginStatus.TempAccount))
            {
                StartGuestFallback(eos);
            }
        }

        /// <summary>Called when the player opens the online menu; allows one retry after a failed login.</summary>
        internal static void OnPlayClicked()
        {
            if (!Enabled)
                return;

            if (DestroyableSingleton<EOSManager>.InstanceExists)
            {
                EOSManager eos = DestroyableSingleton<EOSManager>.Instance;
                if (eos != null && DataManager.Player.Account.LoginStatus == EOSManager.AccountLoginStatus.Offline)
                {
                    if (Time.unscaledTime - _guestFallbackAt < 10f)
                        return;

                    _guestFallbackStarted = false;
                    _onlineApplied = false;
                }
            }

            OnEosReady();
        }

        /// <summary>True while the game claims to be a guest but has no real EOS session yet.</summary>
        internal static bool IsGuestWithoutSession(EOSManager eos)
        {
            try
            {
                return DataManager.Player.Account.LoginStatus == EOSManager.AccountLoginStatus.TempAccount
                       && string.IsNullOrEmpty(SafeProductUserId(eos));
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// True while reading <see cref="EOSManager.UserIDToken"/> would dereference a
        /// platform/session that does not exist yet (official build throws an NRE there).
        /// </summary>
        internal static bool ShouldSuppressToken(EOSManager eos)
        {
            try
            {
                if (!PlatformReady(eos))
                    return true;

                return string.IsNullOrEmpty(SafeProductUserId(eos));
            }
            catch
            {
                return true;
            }
        }

        private static void StartPreferredLogin(EOSManager eos)
        {
            if (_loginStarted)
                return;

            if (!CosmeticsReady())
                return;

            _loginStarted = true;
            _loginStartedAt = Time.unscaledTime;

            if (!SteamAvailable())
            {
                // This is a Steam build: without the Steam client there is no platform
                // account to log in with, so use the device guest account.
                GuestModePlugin.Instance?.Log?.LogInfo(
                    "LoginFlow: no Steam client detected; using a device guest account.");
                StartGuestFallback(eos);
                return;
            }

            GuestModePlugin.Instance?.Log?.LogInfo(
                "LoginFlow: trying the normal Steam/platform login first; the device guest account is the fallback.");
            try
            {
                eos.StartInitialLoginFlow();
            }
            catch (Exception ex)
            {
                Warn("StartInitialLoginFlow", ex);
                StartGuestFallback(eos);
            }
        }

        /// <summary>Sign in with the real EOS device (guest) account, after setting an adult birth date.</summary>
        private static void StartGuestFallback(EOSManager eos)
        {
            if (_guestFallbackStarted && Time.unscaledTime - _guestFallbackAt < 10f)
                return;

            if (!PlatformReady(eos) || !CosmeticsReady())
                return;

            _guestFallbackStarted = true;
            _guestFallbackAt = Time.unscaledTime;

            Run(() => EnsureAdultBirthDate(eos), "EnsureAdultBirthDate");

            GuestModePlugin.Instance?.Log?.LogInfo(
                "LoginFlow: signing in with an EOS device account (non-Steam guest).");

            try
            {
                eos.StartTempAccountFlow();
            }
            catch (Exception ex)
            {
                Warn("StartTempAccountFlow", ex);
            }
        }

        /// <summary>
        /// Device accounts have no KWS age record. Set an adult birth date locally before the
        /// device login so the client's own age/permission checks (and any KWS user creation
        /// that reads it) treat the guest as an adult instead of the old 2009 birth date.
        /// </summary>
        private static void EnsureAdultBirthDate(EOSManager eos)
        {
            try
            {
                Il2CppSystem.DateTime current = DataManager.Player.Age.DateOfBirth;
                if (current.Year >= 2000 || current.Year <= 1900)
                {
                    DataManager.Player.Age.DateOfBirth = new Il2CppSystem.DateTime(1990, 1, 1);
                    DataManager.Player.Save();
                    GuestModePlugin.Instance?.Log?.LogInfo(
                        "LoginFlow: set the device account birth date to 1990-01-01 (adult).");
                }

                SetBoolMember(eos, "isKWSMinor", false);
            }
            catch (Exception ex)
            {
                Warn("EnsureAdultBirthDate", ex);
            }
        }

        private static bool SteamAvailable()
        {
            try
            {
                Type steamManager = Type.GetType("SteamManager, Assembly-CSharp");
                PropertyInfo initialized = steamManager?.GetProperty(
                    "Initialized", BindingFlags.Public | BindingFlags.Static);
                if (initialized == null)
                    return false;

                object value = initialized.GetValue(null);
                return value is bool available && available;
            }
            catch
            {
                return false;
            }
        }

        private static void SetBoolMember(EOSManager eos, string name, bool value)
        {
            try
            {
                PropertyInfo property = typeof(EOSManager).GetProperty(
                    name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (property != null && property.CanWrite)
                {
                    property.SetValue(eos, value);
                    return;
                }

                FieldInfo field = typeof(EOSManager).GetField(
                    name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                field?.SetValue(eos, value);
            }
            catch (Exception ex)
            {
                Warn(name, ex);
            }
        }

        private static void RepairStaleGuestState(EOSManager eos)
        {
            // Do not tear down an in-flight login attempt: the official flow may briefly
            // report TempAccount before the user id is assigned.
            if (!_announced && _guestFallbackStarted && Time.unscaledTime - _guestFallbackAt < 30f)
                return;

            EOSManager.AccountLoginStatus status = DataManager.Player.Account.LoginStatus;
            if (status != EOSManager.AccountLoginStatus.TempAccount &&
                status != EOSManager.AccountLoginStatus.LoggedIn)
                return;

            // The login status is persisted, the EOS session is not. Without a user id the
            // saved state is left over from a previous run, so go back to Offline and let
            // the login flow run again.
            if (!string.IsNullOrEmpty(SafeProductUserId(eos)))
                return;

            DataManager.Player.Account.LoginStatus = EOSManager.AccountLoginStatus.Offline;
            DataManager.Player.Save();
            GuestModePlugin.Instance?.Log?.LogInfo(
                $"LoginFlow: reset stale {status} state left by a previous session.");
        }

        private static void SyncGuestState(EOSManager eos)
        {
            EOSManager.AccountLoginStatus status = DataManager.Player.Account.LoginStatus;

            // A normal Steam/Epic account is already online; leave it untouched.
            if (status == EOSManager.AccountLoginStatus.LoggedIn && !_promoted)
                return;

            if (status != EOSManager.AccountLoginStatus.TempAccount && !_promoted)
                return;

            string puid = SafeProductUserId(eos);
            if (string.IsNullOrEmpty(puid))
                return;

            if (!_announced)
            {
                _announced = true;
                GuestModePlugin.Instance?.Log?.LogInfo($"LoginFlow: device account ready ({puid}).");
            }

            PromoteToOnline(eos);
        }

        /// <summary>
        /// Another mod may reset LoginStatus after our promotion. Re-assert it (throttled)
        /// so the guest session keeps custom-name/free-chat access for its whole lifetime.
        /// </summary>
        private static void EnsurePromoted(EOSManager eos)
        {
            if (!_guestFallbackStarted && !_promoted)
                return; // a real platform account is in use; never override it

            if (DataManager.Player.Account.LoginStatus == EOSManager.AccountLoginStatus.LoggedIn)
                return;

            if (Time.unscaledTime - _promoteReassertAt < 2f)
                return;

            _promoteReassertAt = Time.unscaledTime;
            Run(() => PromoteToOnline(eos), "PromoteToOnline(reassert)");
        }

        /// <summary>
        /// Log which other Harmony owners patch the methods LoginFlow relies on. When two
        /// mods target the same gate, execution order decides the result, so make the
        /// conflict visible in the BepInEx log instead of debugging it blind.
        /// </summary>
        private static void LogPatchConflictsOnce()
        {
            if (_conflictsLogged)
                return;
            _conflictsLogged = true;

            try
            {
                var targets = new List<KeyValuePair<string, MethodBase>>
                {
                    Target("EOSManager", typeof(EOSManager), "Awake"),
                    Target("EOSManager", typeof(EOSManager), "InitializePlatformInterface"),
                    Target("EOSManager", typeof(EOSManager), "Update"),
                    Target("EOSManager", typeof(EOSManager), "StartInitialLoginFlow"),
                    Target("EOSManager", typeof(EOSManager), "LoginWithCorrectPlatform"),
                    Target("EOSManager", typeof(EOSManager), "ContinueInOfflineMode"),
                    Target("EOSManager", typeof(EOSManager), "StartTempAccountFlow"),
                    Target("EOSManager", typeof(EOSManager), "EndFinalPartsOfLoginFlowTempAccount"),
                    Target("EOSManager", typeof(EOSManager), "IsFreechatAllowed"),
                    Target("EOSManager", typeof(EOSManager), "IsMinorOrWaiting"),
                    Target("EOSManager", typeof(EOSManager), "IsFriendsListAllowed"),
                    Target("EOSManager", typeof(EOSManager), "IsAllowedOnline"),
                    Target("EOSManager", typeof(EOSManager), "UserIDToken"),
                    Target("EOSManager", typeof(EOSManager), "DeviceIDUserIDToken"),
                    Target("AccountManager", typeof(AccountManager), "CanPlayOnline"),
                    Target("AccountManager", typeof(AccountManager), "CanMinorSetCustomDisplayName"),
                    Target("MainMenuManager", typeof(MainMenuManager), "Start"),
                    Target("MainMenuManager", typeof(MainMenuManager), "OpenGameModeMenu"),
                    Target("CreateGameOptions", typeof(CreateGameOptions), "CheckChatType"),
                    Target("SignInStatusComponent", typeof(SignInStatusComponent), "SetGuest")
                };

                StringBuilder sb = null;
                foreach (KeyValuePair<string, MethodBase> target in targets)
                {
                    if (target.Value == null)
                        continue;

                    Patches info = Harmony.GetPatchInfo(target.Value);
                    if (info == null || info.Owners == null)
                        continue;

                    string others = null;
                    foreach (string owner in info.Owners)
                    {
                        if (owner == GuestModePlugin.PluginId)
                            continue;
                        others = others == null ? owner : others + ", " + owner;
                    }

                    if (others == null)
                        continue;

                    sb ??= new StringBuilder();
                    sb.AppendLine("  " + target.Key + " <- " + others);
                }

                if (sb != null)
                {
                    GuestModePlugin.Instance?.Log?.LogWarning(
                        "LoginFlow: other mods patch the same methods; patch order can decide the result:\n" + sb);
                }
            }
            catch (Exception ex)
            {
                Warn("LogPatchConflicts", ex);
            }
        }

        private static KeyValuePair<string, MethodBase> Target(string typeName, Type type, string member)
        {
            return new KeyValuePair<string, MethodBase>(typeName + "." + member, FindMethod(type, member));
        }

        private static MethodBase FindMethod(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            MethodInfo method = type.GetMethod(name, flags, null, Type.EmptyTypes, null);
            if (method != null)
                return method;

            PropertyInfo property = type.GetProperty(name, flags);
            if (property == null)
                return null;

            return (MethodBase)property.GetGetMethod(true) ?? property.GetSetMethod(true);
        }

        /// <summary>
        /// The device account is a real EOS account, but the client keeps it in TempAccount
        /// (guest) mode, which hides custom names and free chat. Promote the local status to
        /// LoggedIn and grant the two KWS permissions the UI checks; online auth still uses
        /// the genuine EOS token from the device login.
        /// </summary>
        private static void PromoteToOnline(EOSManager eos)
        {
            bool changed = DataManager.Player.Account.LoginStatus != EOSManager.AccountLoginStatus.LoggedIn;
            if (changed)
                DataManager.Player.Account.LoginStatus = EOSManager.AccountLoginStatus.LoggedIn;

            Run(() => EnsureAdultBirthDate(eos), "EnsureAdultBirthDate");
            Run(GrantPermissions, "GrantPermissions");
            Run(EnsureFreeChat, "EnsureFreeChat");
            MarkLoginFlowFinished(eos);

            if (changed || !_promoted)
            {
                _promoted = true;
                if (!_promoteLogged)
                {
                    _promoteLogged = true;
                    GuestModePlugin.Instance?.Log?.LogInfo(
                        "LoginFlow: device account promoted to online (custom name and free chat unlocked).");
                }
                Run(RefreshAccountVisuals, "RefreshAccountVisuals");
            }

            if (_onlineApplied)
                return;

            _onlineApplied = true;
            Run(() => InvokeIsAllowedOnline(eos), "IsAllowedOnline");
        }

        private static void GrantPermissions()
        {
            if (!DestroyableSingleton<AccountManager>.InstanceExists)
                return;

            AccountManager accountManager = DestroyableSingleton<AccountManager>.Instance;
            if (accountManager == null)
                return;

            SetEnumMember(accountManager, typeof(AccountManager), "freeChatAllowed", "Granted");
            SetEnumMember(accountManager, typeof(AccountManager), "customDisplayName", "Granted");
        }

        private static void SetEnumMember(object target, Type type, string name, string value)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                PropertyInfo property = type.GetProperty(name, flags);
                if (property != null && property.CanWrite)
                {
                    property.SetValue(target, Enum.Parse(property.PropertyType, value));
                    return;
                }

                FieldInfo field = type.GetField(name, flags);
                if (field != null)
                    field.SetValue(target, Enum.Parse(field.FieldType, value));
            }
            catch (Exception ex)
            {
                Warn(name, ex);
            }
        }

        private static void EnsureFreeChat()
        {
            if (DataManager.Settings.Multiplayer.ChatMode != QuickChatModes.FreeChatOrQuickChat)
                DataManager.Settings.Multiplayer.ChatMode = QuickChatModes.FreeChatOrQuickChat;
        }

        private static void RefreshAccountVisuals()
        {
            if (!DestroyableSingleton<AccountManager>.InstanceExists)
                return;

            DestroyableSingleton<AccountManager>.Instance?.UpdateVisuals();
        }

        private static void InvokeIsAllowedOnline(EOSManager eos)
        {
            AccessTools.Method(typeof(EOSManager), "IsAllowedOnline", new[] { typeof(bool) })
                ?.Invoke(eos, new object[] { true });
        }

        private static void RequestPlatformInitialization(EOSManager eos)
        {
            if (_platformInitRequested)
                return;

            _platformInitRequested = true;

            try
            {
                eos.InitializePlatformInterface();
            }
            catch (Exception ex)
            {
                Warn("InitializePlatformInterface", ex);
            }
        }

        private static void MarkLoginFlowFinished(EOSManager eos)
        {
            try
            {
                eos.loginFlowFinished = true;
            }
            catch (Exception ex)
            {
                Warn("loginFlowFinished", ex);
            }

            // IL2CPP interop exposes the private il2cpp field as a property.
            SetBoolMember(eos, "hasRunLoginFlow", true);
        }

        private static void HideLoginOverlays(EOSManager eos)
        {
            try
            {
                if (!DestroyableSingleton<AccountManager>.InstanceExists)
                    return;

                AccountManager accountManager = DestroyableSingleton<AccountManager>.Instance;
                if (accountManager == null)
                    return;

                if (accountManager.waitingText != null)
                    accountManager.waitingText.SetActive(false);
                if (accountManager.postLoadWaiting != null)
                    accountManager.postLoadWaiting.SetActive(false);
                if (accountManager.privacyPolicyBg != null)
                    accountManager.privacyPolicyBg.SetActive(false);

                if (accountManager.signInScreen != null && accountManager.signInScreen.IsOpen())
                    accountManager.signInScreen.OnClose();
            }
            catch (Exception ex)
            {
                Warn("HideLoginOverlays", ex);
            }
        }

        private static string SafeProductUserId(EOSManager eos)
        {
            try
            {
                return eos.ProductUserId ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool PlatformReady(EOSManager eos)
        {
            try
            {
                return eos.PlatformInterface != null;
            }
            catch
            {
                return false;
            }
        }

        private static void Run(Action action, string label)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Warn(label, ex);
            }
        }

        private static void Warn(string label, Exception ex)
        {
            try
            {
                GuestModePlugin.Instance?.Log?.LogWarning($"LoginFlow {label} failed: {ex.Message}");
            }
            catch
            {
                // Never let logging break the patch.
            }
        }
    }
}
