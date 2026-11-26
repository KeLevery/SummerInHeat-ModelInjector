# Summer in Heat — Model Injector V14 (`14.4.12`)

面向 *Summer in Heat*（BepInEx 5）的运行时外部角色模型替换插件，支持静态绑定骨骼校准、30 节手指同步、原生表情映射、实时身材比例适配、布料/伴侣防穿模以及游戏内即时切换与还原。

详细架构、排错记录与回归清单见 [maintenance.md](maintenance.md)。

## 主要特性

- **22 根身体骨骼 + 30 节手指同步**：基于已验证哈希的原生 `dummybone.prefab` 静态绑定参考与导入模型逆绑定矩阵完成骨轴校准，不依赖按 `F7` 瞬间的动画帧。
- **实时身材比例适配与互动对齐**：
  - 实时读取原游戏 `BodyHeight`（136–173 cm）及相邻父子骨段长度，进行无剪切分段比例适配（头部与五官严格保持 `1.0` 等比不变形）；
  - 使用 `ThighMid` 骨盆对齐、胯轴同步（兼容原生 `bip01 Spine` 挂大腿层级）、FinalIK `bip01 L/R Calfxx` 膝关节方向追踪、有限幅脊柱弧线肩部对齐与双臂/双腿两骨 IK；
  - 自动识别场景内活跃男主（`CustomDataInputCustomManager_PC`）腿部/手臂/上躯干胶囊，驱动裙摆、外套下摆、胸前/袖口丝带及喇叭袖口避让穿模。
- **原生表情与服饰联动**：读取原生眼睛/眉毛 BlendShape 与嘴部骨骼/Paku 张嘴量映射至导入模型；支持小光可分离服饰与卡芙卡外套/眼镜状态同步。
- **原生渲染精确过滤**：通过 Harmony 过滤 `RenderOverrideEye` 双通道防止原生眼睛叠影，同时放行挂载在 `CH_Prefub_A` 下的互动男主生殖器（`PC_penis*`/`Zng_penis*` 及马赛克）、前戏道具、粒子与房间背景。
- **安全可逆安装**：`Deploy.ps1` 内置游戏进程退出检查、DLL 与游戏骨架 bundle SHA256 校验、安装前自动备份与 `-Restore` 原子回滚。

## 游戏内快捷键

| 按键 | 功能 |
|---|---|
| `F5` | 打开/关闭模型切换菜单（含“身材分段比例适配”与“裙摆/丝带/袖口防穿模”实时开关） |
| `F7` | 载入并绑定当前选中模型 |
| `F8` | 立即卸载替换模型并完整恢复原游戏角色 |
| `F9` | 将详细绑定、表情、残差与实时网格对比诊断写入 `BepInEx/model_injector_log14.txt` |
| `F6` | 切换骨骼轴向扭转（Twist）传递诊断开关 |

## 安装与恢复

> 本仓库仅包含插件源码、编译好的 `ModelInjectorV14.dll`、脚本、测试与文档，**不包含第三方角色模型资源（`models/`）**。请在游戏根目录自行放置对应模型文件（路径与哈希见 `source/*-model-profile.json`）。

1. 确保游戏已安装 BepInEx 5，且 **`SummerInHeat.exe` 已完全退出**。
2. 将本仓库放到游戏目录下（或任意目录），在 PowerShell 中执行：
   ```powershell
   # 若仓库位于 <GameRoot>\ModelInjector-Expressions-14.4.0 下，可省略 -GameRoot
   .\Deploy.ps1 -GameRoot "D:\Games\SummerInHeat"
   ```
3. 回退到安装前的插件状态：
   ```powershell
   .\Deploy.ps1 -GameRoot "D:\Games\SummerInHeat" -Restore
   ```
4. 安装或恢复后重新启动游戏。

## 从源码构建与离线验证

需要 .NET SDK 8.0+ 与本地游戏目录中的托管程序集（`SummerInHeat_Data/Managed/*.dll` 与 `BepInEx/core/*.dll`）。若本仓库不在 `<GameRoot>` 的直接子目录下，传入 `-p:GameRoot="<你的游戏目录>"` 即可：

```powershell
# 构建插件 DLL
dotnet build source/ModelInjectorV14.csproj -c Release -p:GameRoot="<GameRoot>"

# 运行骨骼/比例/IK/防穿模/渲染过滤单元测试
dotnet run --project source/tests/RetargetTests.csproj -c Release -p:GameRoot="<GameRoot>" -- "<GameRoot>"

# 运行表情映射单元测试
dotnet run --project source/tests/ExpressionTests.csproj -c Release -p:GameRoot="<GameRoot>"

# 运行隔离部署与回滚测试
& source/tools/Test-Deployment.ps1 -DeployScript ./Deploy.ps1
```

离线检查记录见 [validation/automated-checks.txt](validation/automated-checks.txt)。离线测试通过不替代游戏内实机视觉验证。

## 说明

- 本项目仅包含插件代码与工具脚本，不包含任何游戏原文件或受版权保护的第三方角色模型。
- 仅面向个人学习与本地 Mod 维护使用，请勿在游戏运行时手动覆盖插件 DLL。
