[English](README.md) | 中文

# GuestMode

让 **Among Us** 在没有 Steam 账号、无法完成平台登录时，自动改用 **EOS 设备游客账号（Device ID）** 在线游戏。但无法绕过官方服务器KMS验证，只能玩私服。

实现了与 [Reactor.RemoveAccounts](https://github.com/NuclearPowered/Reactor.RemoveAccounts) 类似的目标，但走的是**真实登录**而不是伪造状态：

1. 启动时优先尝试正常的 Steam 平台登录；
2. 平台不可用或登录失败时，回退到真实的 EOS 设备游客账号（非 Steam 账号）；


---

## 功能

- **平台优先登录**：检测 `SteamManager.Initialized`；有 Steam 就调用原版 `EOSManager.StartInitialLoginFlow()`，没有（或 Steam 登录失败）则回退到设备游客登录。Epic 登录目前不在检测范围内。
- **设备游客回退**：调用官方 `EOSManager.StartTempAccountFlow()`，使用真实的 EOS Device ID 账号（`CreateDeviceId` → `LoginWithDeviceID`），拿到真实的 `ProductUserId` 和 `UserIDToken`。
- **修复旧版残留状态**：如果存档里残留了没有真实会话的 `TempAccount` / `LoggedIn`，启动时重置为 `Offline` 并保存，避免 matchmaker 里 `UserIDToken` 空引用。
- **Token 保护**：平台未就绪或 PUID 为空时，`UserIDToken` / `DeviceIDUserIDToken` 返回空串，让 matchmaker 干净地报告“未登录”，而不是抛异常。
- **本地在线提升**：游客登录成功后，在内存中把 `LoginStatus` 提升为 `LoggedIn`，授予 `freeChatAllowed`、`customDisplayName` 权限，设置自由聊天，并刷新账号 UI。**不会写回存档**，下次启动仍按真实登录结果处理。
- **成人生日**：设备账号没有 KWS 年龄记录，本地把生日设为 `1990-01-01`、`isKWSMinor = false`，避免游客账号被当成未成年人限制聊天。
- **在线按钮兜底**：`IsAllowedOnline(bool)` 以 `Priority.Last` 强制为 `true`，防止其它模组（例如 Debug 构建的角色模组）把“在线游戏”按钮禁用。
- **账号灯修正**：游客状态原本显示紫色“错误”灯，改为正常在线绿色（纯显示，账号仍是游客）。
- **FilterPopUp 修复**：关闭筛选弹窗时原版会在已隐藏的 GameObject 上启动协程并报错，这里跳过非激活状态下的 tooltip 更新。
- **库存检查延迟**：在 `HatManager` 加载完成前跳过 `InventoryManager.CheckEquipped()`，避免设备登录过快导致 `ArgumentNullException(source)`。
- **冲突诊断**：启动时通过 `Harmony.GetPatchInfo` 检查是否有其它模组同时修改了相同方法，并写入日志。

## 环境要求

- Among Us **Steam / Epic 官方版**（IL2CPP），已在 `2026.9.29` 上验证；
- **BepInEx 6.0.0-be**（IL2CPP 版，`BepInEx\core` 与 `BepInEx\interop` 齐全）；
- .NET 6 运行时（构建需要 .NET SDK）。

## 安装

1. 安装 BepInEx 6 IL2CPP（首次运行游戏生成 `BepInEx\interop`）；
2. 把 `GuestMode.dll` 放到：

   ```
   <Among Us>\BepInEx\plugins\GuestMode.dll
   ```

3. 启动游戏。

卸载：删除 `BepInEx\plugins\GuestMode.dll` 和 `BepInEx\config\me.bidge.guestmode.cfg`。

## 配置

首次运行后生成 `BepInEx\config\me.bidge.guestmode.cfg`：

```ini
[LoginFlow]

## Use the normal Steam/Epic login when available, otherwise sign in with an EOS device (guest) account.
# Setting type: Boolean
# Default value: true
Enabled = true
```

关闭后插件不介入登录流程（所有 Harmony 补丁短路）。

## 日志

正常启动时可以看到：

```
[Info   :LoginFlow] LoginFlow loaded.
[Info   :LoginFlow] LoginFlow: no Steam client detected; using a device guest account.
[Info   :LoginFlow] LoginFlow: set the device account birth date to 1990-01-01 (adult).
[Info   :LoginFlow] LoginFlow: signing in with an EOS device account (non-Steam guest).
[Info   :LoginFlow] LoginFlow: device account promoted to online (custom name and free chat unlocked).
[Info   :LoginFlow] LoginFlow: device account ready (0002xxxxxxxxxxxxxxxxxxxxxxxxxx).
```

有 Steam 时第一行会变成：

```
LoginFlow: trying the normal Steam/platform login first; the device guest account is the fallback.
```

如果看到：

```
LoginFlow: other mods patch the same methods; patch order can decide the result:
```

说明有其它模组也在改同一批账号方法，补丁顺序可能影响结果，建议逐项排查。

## 构建

```bash
dotnet build GuestMode.csproj -c Release
```

`Directory.Build.props` 会自动寻找游戏目录，顺序为：

1. `local.props` 中的 `<AmongUs>...</AmongUs>`；
2. `AMONG_US_PATH` 环境变量；
3. 命令行 `-p:AmongUs="..."`；
4. 常见 Steam 库路径（C:/D:/E:/F:）。

也可以用 `run.ps1`：构建、部署到 `BepInEx\plugins`，可选启动游戏。

```powershell
.\run.ps1              # 构建 + 部署 + 启动
.\run.ps1 -Run false   # 只构建
```

## 项目结构

```
GuestMode.csproj          项目文件（AssemblyName: GuestMode）
Plugin.cs                 BepInPlugin 入口
LoginFlow.cs              登录状态机：平台优先、游客回退、提升、权限、诊断
LoginFlowPatch.cs         EOSManager / AccountManager / MainMenuManager 等 Harmony 补丁
GuestAccountPatch.cs      账号灯紫色 → 绿色
FilterPopUp.cs            原版 FilterPopUp 协程报错修复
```

## 与其它模组的兼容性

- 本模组大量使用 Harmony Patch，**可能与其它修改账号/登录/在线状态的模组冲突**；
- 与 **AUnlocker** 功能重叠（它也有 `IsFreechatAllowed`、`CanPlayOnline`、`IsMinorOrWaiting` 等补丁），不要同时安装；
- 与角色模组一般可以共存，但 Debug 构建的角色模组可能自带“只有特定用户名才能在线”的调试限制（例如 TONX 的 Debug 版），请使用其 **Release** 构建；
- 启动日志会列出冲突的补丁所有者，便于排查。

## 已知限制

- **生日只改本地**：设备账号在 EOS/KWS 服务端的年龄记录不会改变；如果官方服务器仍然按服务端权限拒绝自由聊天，客户端补丁无法绕过。
- **官方服务器自由聊天**：部分官方大厅仍会提示 `Free Chat lobbies require permission...`，此时请选择 **Quick Chat**，或使用私人/社区服务器。该限制由服务端策略决定。
- **游客账号没有好友列表**：插件会主动隐藏好友列表按钮，避免查询无账号数据时报错。
- **账号仍是游客**：不会创建可跨设备使用的正式账号，也无法使用需要真实账号的功能（好友、账号绑定、部分商店内容）。
- **不提供绕过封禁的能力**。
