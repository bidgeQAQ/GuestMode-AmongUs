using HarmonyLib;

namespace GuestMode;

/// <summary>
/// The vanilla account tab draws the <see cref="EOSManager.AccountLoginStatus.TempAccount"/>
/// state with the purple guest/error light (its own switch branch is logged as "ERROR MODE").
/// A device (non-Steam) account is a working online account, so show the regular online
/// colour instead of the error-looking purple one.
/// Cosmetic only: the account stays a guest and the guest notice remains visible.
/// </summary>
[HarmonyPatch(typeof(SignInStatusComponent), nameof(SignInStatusComponent.SetGuest))]
internal static class GuestAccountPatch
{
    public static void Postfix(SignInStatusComponent __instance)
    {
        if (!LoginFlow.Enabled) return;
        __instance.SetOnline();
    }
}
