# 尖塔时光机 · Spire Time Machine v0.14.1

《杀戮尖塔 2》的平衡回调模组。在主菜单选择「时光回溯」（Time Machine），可以逐项还原卡牌、怪物、遗物、先古和事件的历史改动。「机制」页收录能力和药水规则。此版使用游戏原生模组系统，在 Windows 版游戏 `v0.114.0` 上验收。五份补丁清单收录了 398 条变动记录，每个条目可选的历史版本见其预览下拉框。

## 安装与升级

1. 退出游戏。打开 Steam 库，右键 **Slay the Spire 2 → 管理 → 浏览本地文件**。
2. 解压 `SpireTimeMachine-v0.14.1.zip`，将里面的 `SpireTimeMachine` 文件夹复制到游戏目录的 `mods` 下。首次安装时可新建 `mods`。从旧版升级时，请一并替换以下三个文件。

   ```text
   Slay the Spire 2/
   └── mods/
       └── SpireTimeMachine/
           ├── mod_manifest.json
           ├── SpireTimeMachine.dll
           └── SpireTimeMachine.pck
   ```

3. 启动游戏。首次遇到「是否要加载模组？」时选择「加载模组」，按提示重启。也可以在 **设置 → 模组** 中检查「Spire Time Machine (尖塔时光机)」是否已启用。加载成功后，主菜单会出现「时光回溯」。

## 使用

- **切换单个条目。** 选择分类或搜索名称。左栏是当前生效版本，右栏是预览。在「预览」中选好目标版本，点击「应用」后生效。遇到本游戏版本无法应用的条目，按钮会变成琥珀色禁用状态，悬停可查看原因。
- **批量切换。** 打开「一键预设 ▾」，选择 **撤回全部「不利」** 或按卡牌、怪物等分类回调。可将自己调整后的组合保存为预设，或选「恢复默认 (v0.114.0)」恢复现行规则。
- **新局与续局。** 开局前在主菜单配好规则。进行中的对局锁定配置，续玩有绑定记录的存档时会恢复建局时的规则。单人或主机成功结算、且本地续局主档和备份都已清除后，模组会回收这一局的绑定。存退、断线和客户端会保留记录，主菜单直接弃局及历史旧记录也可能保留。

### 用外骨骼虫检查版本差异

进入「怪物」并搜索「外骨骼虫」。两栏的「难以杀灭」（Hard to Kill）会标出上限在格挡之前还是之后生效。下表以单次受到 **20** 点伤害、已有 **7** 点格挡为例。

| 所选游戏规则 | A8 初始生命 | 难以杀灭 | 实际损失生命 |
|---|---|---|---:|
| 当前 v0.114.0 | 26–30 | 格挡后生命损失上限 9 | 9 |
| v0.113.0 | 26–30 | 格挡前伤害上限 9 | 2 |
| v0.107.1 | 25–29 | 格挡前伤害上限 9 | 2 |

## 多人联机

所有玩家先安装同一份 `SpireTimeMachine-v0.14.1.zip` 发行包。房主打开 **时光回溯 → 联机码 ▾ → 复制联机配置码**，默认会为内置条目生成以 `STM2:` 开头的紧凑配置码。队友复制整段代码后，可先选「比对剪贴板联机码差异」，再选「从剪贴板导入联机码」。建房、加入或重连时，游戏会核对模组版本、实际生效的规则指纹和补丁清单摘要。

新版也能导入以 `STM1:` 开头的旧配置码。要向只支持旧格式的玩家分享预设，选择「复制旧版兼容码 (STM1)」。一起开局前，双方仍需安装同一发行包并同步配置。

反馈条目问题时，请附上游戏和模组版本、条目名称、当前与预览版本，以及能重现问题的操作。如果游戏报错，可附当次日志。

## English quick start

Spire Time Machine v0.14.1 covers 398 balance changes across five patch manifests and has been tested with the Windows version of Slay the Spire 2 v0.114.0.

Exit the game and extract `SpireTimeMachine-v0.14.1.zip`. Copy its `SpireTimeMachine` folder into the game's `mods` directory. When upgrading, replace all three files shown above. Enable the mod in the game's mod settings, restart when prompted, and open **Time Machine** on the main menu.

Choose an entry, compare the active and preview versions, then apply it before starting a run. Under **Monsters → Exoskeleton**, **Hard to Kill** caps damage at 9 before Block in both historical snapshots. In the current game it caps HP loss at 9 after Block.

For co-op, install the same release ZIP on every machine. The host can use **Co-op → Copy Co-op Code** to share a compact `STM2:` code for the built-in entries. Teammates can use **Compare with Clipboard Co-op Code** to inspect the differences and **Import Code from Clipboard** to apply them. The game checks the mod version, active rules and patch manifest when you connect.

You can also import older `STM1:` codes. To share a preset with someone who uses an older importer, select **Copy Legacy Code (STM1)**. Before playing together, install the same release ZIP and synchronize your selections.
