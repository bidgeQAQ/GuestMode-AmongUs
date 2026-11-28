[English](README.en.md) | [中文](README.md)

# GuestMode (plugin name: LoginFlow)

Play **Among Us** online when there is no Steam account and the normal platform login cannot be completed, by automatically falling back to a real **EOS device (guest) account**.

It aims for the same goal as [Reactor.RemoveAccounts](https://github.com/NuclearPowered/Reactor.RemoveAccounts), but uses a **real login** instead of faking the account state:

1. On startup, try the normal Steam platform login first;
2. If the platform is unavailable or the login fails, fall back to a real EOS device guest account (non-Steam account);
3. After a successful login, promote the local account to the "online" state to unlock custom names and free chat;
4. Fix several guest-account display issues and vanilla bugs.

> The plugin shows up as `LoginFlow` in the BepInEx log; the DLL and project are named `GuestMode`.

---

## Features

- **Platform-first login**: checks `SteamManager.Initialized`; when Steam is available it calls the vanilla `EOSManager.StartInitialLoginFlow()`, otherwise (or when Steam login fails) it falls back to the device guest login. Epic login is not detected at the moment.
- **Device guest fallback**: calls the official `EOSManager.StartTempAccountFlow()`, using a real EOS Device ID account (`CreateDeviceId` → `LoginWithDeviceID`) to obtain a real `ProductUserId` and `UserIDToken`.
- **Repair stale state**: if the save file still claims `TempAccount` / `LoggedIn` without a real session, it is reset to `Offline` and saved on startup, preventing the `UserIDToken` null-reference inside the matchmaker.
- **Token guards**: while the platform is not ready or the PUID is empty, `UserIDToken` / `DeviceIDUserIDToken` return an empty string so the matchmaker cleanly reports "not logged in" instead of throwing.
- **Local online promotion**: after the guest login succeeds, `LoginStatus` is promoted to `LoggedIn` in memory, `freeChatAllowed` and `customDisplayName` are granted, free chat is enabled, and the account UI is refreshed. **Nothing is written back to the save file**; the next launch starts again from the real login result.
- **Adult birth date**: device accounts have no KWS age record, so the local birth date is set to `1990-01-01` and `isKWSMinor = false`, keeping the guest account from being treated as a minor with chat restrictions.
- **Online button backstop**: `IsAllowedOnline(bool)` is forced to `true` with `Priority.Last`, so other mods (for example debug builds of role mods) cannot disable the Play Online button.
- **Account light fix**: the guest state originally shows a purple "error" light; it now shows the normal online green light (display only, the account remains a guest).
- **FilterPopUp fix**: the vanilla game starts a coroutine on a hidden GameObject when the filter popup closes and logs an error; tooltip updates are now skipped while the popup is inactive.
- **Deferred inventory check**: `InventoryManager.CheckEquipped()` is skipped until `HatManager` has finished loading, avoiding `ArgumentNullException(source)` when the device login completes very quickly.
- **Conflict diagnostics**: on startup, `Harmony.GetPatchInfo` is used to detect other mods that patch the same methods, and the conflicts are written to the log.

## Requirements

- Among Us **Steam / Epic official build** (IL2CPP), verified on `2026.9.29`;
- **BepInEx 6.0.0-be** (IL2CPP build with `BepInEx\core` and `BepInEx\interop`);
- .NET 6 runtime (the .NET SDK is required to build).

## Installation

1. Install BepInEx 6 IL2CPP (run the game once to generate `BepInEx\interop`);
2. Copy `GuestMode.dll` to:

   ```
   <Among Us>\BepInEx\plugins\GuestMode.dll
   ```

3. Start the game.

Uninstall: delete `BepInEx\plugins\GuestMode.dll` and `BepInEx\config\me.bidge.guestmode.cfg`.

## Configuration

`BepInEx\config\me.bidge.guestmode.cfg` is created on first launch:

```ini
[LoginFlow]

## Use the normal Steam/Epic login when available, otherwise sign in with an EOS device (guest) account.
# Setting type: Boolean
# Default value: true
Enabled = true
```

When disabled, the plugin does not touch the login flow (every Harmony patch short-circuits).

## Logs

A normal launch looks like this:

```
[Info   :LoginFlow] LoginFlow loaded.
[Info   :LoginFlow] LoginFlow: no Steam client detected; using a device guest account.
[Info   :LoginFlow] LoginFlow: set the device account birth date to 1990-01-01 (adult).
[Info   :LoginFlow] LoginFlow: signing in with an EOS device account (non-Steam guest).
[Info   :LoginFlow] LoginFlow: device account promoted to online (custom name and free chat unlocked).
[Info   :LoginFlow] LoginFlow: device account ready (0002xxxxxxxxxxxxxxxxxxxxxxxxxx).
```

With Steam installed, the first line becomes:

```
LoginFlow: trying the normal Steam/platform login first; the device guest account is the fallback.
```

If you see:

```
LoginFlow: other mods patch the same methods; patch order can decide the result:
```

another mod also patches the same account methods, and the patch order may affect the result; check them one by one.

## Building

```bash
dotnet build GuestMode.csproj -c Release
```

`Directory.Build.props` locates the game automatically, in this order:

1. `<AmongUs>...</AmongUs>` in `local.props`;
2. the `AMONG_US_PATH` environment variable;
3. the command line `-p:AmongUs="..."`;
4. common Steam library paths (C:/D:/E:/F:).

You can also use `run.ps1`: it builds, deploys to `BepInEx\plugins`, and optionally launches the game.

```powershell
.\run.ps1              # build + deploy + launch
.\run.ps1 -Run false   # build only
```

## Project layout

```
GuestMode.csproj          project file (AssemblyName: GuestMode)
Plugin.cs                 BepInPlugin entry point
LoginFlow.cs              login state machine: platform first, guest fallback, promotion, permissions, diagnostics
LoginFlowPatch.cs         Harmony patches for EOSManager / AccountManager / MainMenuManager, etc.
GuestAccountPatch.cs      purple account light -> green
FilterPopUp.cs            fixes the vanilla FilterPopUp coroutine error
```

## Compatibility

- The mod uses many Harmony patches and **may conflict with other mods that change account, login, or online state**;
- It overlaps with **AUnlocker** (which also patches `IsFreechatAllowed`, `CanPlayOnline`, `IsMinorOrWaiting`, and others), so do not install both;
- It generally coexists with role mods, but debug builds of role mods may include a debug restriction such as "only a specific Windows user may play online" (for example the TONX debug build); use their **Release** build instead;
- The startup log lists the owners of conflicting patches to make troubleshooting easier.

## Known limitations

- **The birth date is local only**: the age record of the device account on EOS/KWS servers is unchanged; if the official server still denies free chat based on server-side permissions, client patches cannot bypass it.
- **Free chat on official servers**: some official lobbies still show `Free Chat lobbies require permission...`; in that case choose **Quick Chat**, or use private/community servers. The restriction is decided by server policy.
- **Guest accounts have no friends list**: the plugin hides the friends list button to avoid errors when querying account data that does not exist.
- **The account remains a guest**: it does not create a portable official account, and features that require a real account (friends, account linking, some store content) are unavailable.
- **It does not provide any way to bypass bans**.
