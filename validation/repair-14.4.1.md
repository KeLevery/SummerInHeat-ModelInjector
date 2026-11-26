# 14.4.1 导入回归修复

14.4.0 的真实运行失败：Kafka、Hikari、Mutsuki 均在 TriLib `GeometryGroup<T>.GenerateMesh` 的 IL_0599 抛出 `InvalidCastException`；Soldier 使用默认选项，可成功绑定。这不是菜单未响应。

根因：14.4.0 对三个表情模型显式设置 `MergeVertices=false`。游戏内置 TriLib 的读取器使用 `SinglyLinkedList<T>`，而 `GenerateMesh` 在 IL_0599 强制转换为 `List<T>`。正常的 `MergeVertices` 步骤生成 `List<T>`，同时重映射 BlendShape 索引。关闭该步骤触发异常。

修复：对这三个模型设置 `MergeVertices=true`，保留形态导入及单 primitive 面部拆分。Soldier 沿用默认加载设置。未修改任何游戏程序集或原始模型资源。

## 已有证据

- 14.4.1 Release 编译：0 警告、0 错误。
- 对编译产物检查：MergeVertices=true，ImportBlendShapes=true。
- 本次重新执行安装与回退测试：29 项通过（隔离目录）。
- 当前 14.4.0 游戏进程中，通过 RuntimeUnityEditor 运行限定于 ModelInjector 自有加载的临时 Harmony 前缀，将同一选项修正为 true。该探针源码在 `source/tools/ImportCompatibilityProbe.cs`，只在内存生效。
- 点击原有 F5 菜单：Kafka（22 网格，21 表情目标）、Hikari（18 网格，70 表情目标）、Mutsuki（8 网格，80 表情目标）全部成功载入；均 BIND OK 22/22，原生表情源 42 个，Paku=True。
- 日志对应 22:33:52 Kafka、22:34:36 Hikari、22:35:47 Mutsuki。切换时记录恢复原生 228 个 renderer 状态。连续同步没有退化帧，hipError=0。

以上是“14.4.0 加临时修复”的实际结果，不能等同于 14.4.1 新进程验证。永久包安装及重新启动后的结果另见 installation.json。

## 验证边界

此回归的修复依据实际导入成功。此前 9,037 项离线断言覆盖映射、资产、骨骼与安装，不覆盖 TriLib 在 Unity 中的导入；它们不能证明运行成功。材质观感、所有特殊表情和场景重新绑定仍应按实际证据单独记录。
