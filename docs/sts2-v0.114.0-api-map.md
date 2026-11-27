# Slay the Spire 2 (`v0.114.0`) 底层 API 测绘笔记

- **游戏版本**：`v0.114.0`（commit `a7b9a9c0`，`2026-11-25`）
- **引擎版本**：`Godot 4.5.1.stable.mono.official.f62fdbde1`
- **运行时**：`.NET 9.0`（`Microsoft.NETCore.App 9.0.7`）
- **游戏内置依赖**：`sts2.dll`、`0Harmony.dll`（`2.4.2.0`）、`GodotSharp.dll`（`4.5.1.0`）、`SmartFormat`（`3.3.0`）、`System.IO.Hashing`（`9.0.0`）

## 1. Mod 加载与生命周期（`MegaCrit.Sts2.Core.Modding.ModManager`）
- **扫描路径**：`<GameDir>/mods/`（递归扫描 `.json` 清单）。
- **加载顺序**：在 `ModelDb.Init()` 和 `LocManager.Initialize()` **之前**完成 Mod 加载与 `[ModInitializer]` 调用。
- **清单格式（`ModManifest`）**：
  - 字段：`id`、`name`、`author`、`description`、`version`、`has_pck`、`has_dll`、`dependencies`（`[{ id, min_version }]`）、`affects_gameplay`、`min_game_version`。
  - 自动按 `id + ".dll"` 与 `id + ".pck"` 加载同目录下的程序集与资源包。
  - `HandleAssemblyResolveFailure` 自动将 `sts2` 与 `0Harmony` 引用重定向到游戏内置程序集，Mod 无需重复携带 `0Harmony.dll`。
- **原生本地化合并（`ModManager.GetModdedLocTables`）**：
  - 路径约定：`res://<modId>/localization/<lang>/<tableFile>.json`（例如 `res://SpireTimeMachine/localization/zhs/main_menu_ui.json`）。
  - `LocManager` 在加载各语言表时自动调用 `locTable.MergeWith(...)` 合并。

## 2. 主菜单与原生 UI（`MegaCrit.Sts2.Core.Nodes.Screens.MainMenu`）
- **`NMainMenu`**：
  - 按钮容器：`MainMenuTextButtons`（`%MainMenuTextButtons`），子项为 `NMainMenuTextButton`。
  - 焦点光标动效：`ConnectMainMenuTextButtonFocusLogic()` 遍历 `%MainMenuTextButtons` 下所有 `NMainMenuTextButton` 自动挂载金色左右光标（`_buttonReticleLeft` / `_buttonReticleRight`）。
  - 背景模糊遮罩：`EnableBackstop()` / `DisableBackstop()`。
  - 子页面栈：`SubmenuStack`（`NMainMenuSubmenuStack`），在 `_Ready()` 时预实例化 `NSettingsScreen`（内置原生 `NBackButton`）。
- **外部 DLL 重要限制**：`GodotPlugins.Game.Main` 仅对主程序集执行 `ScriptManagerBridge.LookupScriptsInAssembly`，故 Mod UI 应使用内置 Godot 控件 + 克隆游戏原生控件的纯组合模式，避免自定义 `GodotObject` 子类导致桥接异常。

## 3. 核心游戏模型（`MegaCrit.Sts2.Core.Models`）
- **`ModelDb`**：
  - 中心字典 `_contentById[ModelId]` 缓存所有 `Canonical` 实例。
  - 聚合入口：`AllCards`、`Monsters`、`AllRelics`、`AllAncients`、`AllPowers`。
- **`CardModel`**：
  - 构造传参设定 `CanonicalEnergyCost`、`Type`、`Rarity`、`TargetType`。
  - `EnergyCost`（懒初始化 `_energyCost`）、`LocalKeywords`（懒初始化 `_keywords`）、`DynamicVars`（懒初始化 `_dynamicVars` from `CanonicalVars`）。
  - 升级逻辑：`OnUpgrade()`（修改 `DynamicVars` / `EnergyCost` / 关键词）。
- **`MonsterModel`**：
  - `MinInitialHp` / `MaxInitialHp` 决定初始生命；招式数值多为子类内部 `private int` 属性（结合 `AscensionHelper.GetValueIfAscension(...)`），天然适合统一的属性 Getter Postfix 补丁。
  - 行为状态机：`GenerateMoveStateMachine()`，在 `SetUpForCombat()` 时构建。
- **`RelicModel` & `AncientEventModel`**：
  - `RelicModel` 具备 `Rarity`、`CanonicalVars`、`DynamicVars`（自动注入 `DynamicDescription` 与 `DynamicEventDescription`）。
  - `AncientEventModel` 的先古祝福选项通过 `RelicOption<T>()` 包装 `RelicModel` 实例，因此绝大部分先古祝福数值改动与遗物共享同一套拦截链路。

## 4. 本地化覆写（`MegaCrit.Sts2.Core.Localization`）
- `LocTable.GetRawText(string key)` 为所有文案取词的唯一底层通道，且支持 `LocManager.Instance.Language` 判断当前语言代码（`zhs` / `eng` 等），非常适合在 M3 挂载动态 Overlay 覆写 Tier 2/3 重做实体的旧文案。
