# 模型插件维护记录：14.4.12

14.4.12 修复 H 场景下**男性生殖器与前戏道具不显示**的根因：原游戏将互动用男性生殖器网格（`PC_penis`、`PC_penis_fera`、`PC_penis_handR`、`PC_penis_footL`、`PC_penis_anal`、`Zng_penis` 及对应 `*_moza`/`*_moza_Sub` 马赛克）和前戏道具/房间背景（`Zng_*`、`BG*`）挂载在 `CH_Prefub_A` 下并绑定其互动虚拟骨，旧版隐藏逻辑与 `OverrideEye` 过滤器将它们一并屏蔽。14.4.11 修复原生 `bip01 Spine` 挂大腿导致的胯轴错位、改用 FinalIK 实际膝关节 `bip01 L/R Calfxx`、关闭比例适配时不强拉腿部 IK，并加入男主手臂胶囊与原生/导入实机网格对比诊断。14.4.10 修复躯干直立校准、脊柱弧线肩部对齐、等比手掌适配与丝带/袖口伴侣避让。14.4.9 引入实时身高与分段比例适配、`ThighMid` 骨盆对齐、双臂/双腿端点 IK 与裙摆胶囊避让。

## 保留男主生殖器、前戏道具与场景渲染（14.4.12）

- **根因证据**：14.4.10 与 14.4.11 实机日志均记录到 `EYE DRAW suppressed CH_Prefub_A/CHbase/PC_penis`、`PC_penis_moza`、`PC_penis_moza_Sub`（及 `CH_Prefub_A/BG20item01/*`）。`DiscoverVisibility` 关闭了它们的 `Renderer.enabled`，`SkipNativeEyeDraw` 又拦截了它们的 `RenderOverrideEye` 透视渲染通道，导致互动中只剩男主骨架上的 `PC01_tama` 而看不到生殖器本体。
- **修复方式**：在 [BodyFitMath.cs](source/BodyFitMath.cs) 中新增 `ShouldPreserveNativeRenderer`，并在 [InjectorPluginV14.cs](source/InjectorPluginV14.cs) 的 `HideOriginalRenderer` 与 `SkipNativeEyeDraw` 两处同时放行 `PC_penis*`（含 `fera`/`handR`/`footL`/`anal` 及 `*_moza`/`*_moza_Sub`）、`Zng_*`（前戏生殖器/手/口/道具）、`PC0*`/`PC1*`、`HS01_penis*`/`HS_rotor*`、`BG<数字>*` 房间对象及 `ParticleSystemRenderer`；所有原生女角色身体、脸部、眼睛（`FC00*`/`OverrideEye_DelL/R`）、头发、服装与 `BD20_pussy*` 仍保持 100% 隐藏。
- **14.4.11 实机诊断记录**：确认 `calfVsCalfxx=2.71cm/2.59cm`、`handL/R=0.0000m`、`pelvis=0.0000m`、`thighMid=0.0000m`、`partnerCapsules=9`，并明确了原生 `Height=0.872` 时 `spine.lossyScale=1.11` 与 `lThigh.lossyScale=0.94`。14.4.12 实机画面待用户重启确认。

## 互动姿态校准、手部与伴侣防穿模（14.4.10）

- **脊柱/躯干直立参考系校准（消除胸腔永久前倾）**：旧版对 `Hips`→`Spine`→`Spine1`→`Spine2`→`Neck`→`Head` 用子减父骨段方向做校准，会把不同骨架自身的脊柱 S 曲差强行压成原生直脊柱，导致静止即产生永久俯仰偏置（卡芙卡与睦月 `Spine2` 胸腔向前塌 `+13.5°/+13.8°`，睦月 `Spine` 后折 `-21.9°`，小光 `Hips/Spine1` 折角 `-10.1°/+9.4°`）。14.4.10 在 [InjectorPluginV14.cs](source/InjectorPluginV14.cs) 与 [BodyFitMath.cs](source/BodyFitMath.cs) 中改用双方静态绑定 `BodyFrame`（`IsTorsoJoint`）校准 6 根躯干骨并按完整旋转增量驱动，使全部模型在静止及前倾互动中保持 0° 胸腔偏置，同时保留 16 根四肢骨段的精确几何方向校准。
- **有限幅脊柱弧线肩部对齐**：由于原生大腿挂在 `bip01 Spine` 下且各模型椎骨分段比例差异大（卡芙卡 `Hips→Spine` 仅原生 51%，`Spine1→Spine2` 为 150%），深跪前倾时仅对齐 `ThighMid` 仍会让肩胸漂移 3–5 cm。14.4.10 在 `AlignPelvisAnchor()` 后加入 `ApplySpineArcAlignment()`（最大限幅 `±12°`、死区 `0.5°`，按 `50%/35%/15%` 平滑分配至 `Spine/Spine1/Spine2`，并严格锁回 `Neck`/`Head`/`LeftHand`/`RightHand` 世界旋转），在不移动 `ThighMid` 且不变形头部的前提下将双肩中点拉齐至原生互动弧线。
- **手掌等比尺寸适配（仅末级 `Hand` 骨）**：导入模型的按身高缩放后手掌（`Hand→Middle1`）比原生（`4.93 cm`）偏大 28%–54%（卡芙卡 `6.32 cm`、睦月 `6.49 cm`、小光 `7.57 cm`）。14.4.10 在 [BodyFitRuntime.cs](source/BodyFitRuntime.cs) 中仅对末级 `LeftHand`/`RightHand` 应用严格等比缩放（限幅 `0.80–1.05`，零剪切、保留全部 30 节手指局部旋转；`Head` 严格保持 `1.0` 不动），将卡芙卡手掌收敛至与原生相差约 `1.3 mm`。
- **前臂零偏移扭转骨递归投影与收紧四肢 IK**：`AddSegmentChain` 新增对零偏移扭转承载体（如卡芙卡 `Skn_L/R_ForeArm_Twist01`）下严格共线子骨（`Twist02`/`Twist03`，垂直偏差 `< 5%`）的递归投影，确保宽袖口随前臂分段长度同步平移且不触碰非共线的肩披外套袖；双臂/双腿两骨 IK 权重曲线收紧为 `deadZone=0.006, rampSpan=0.024, maxWeight=1.0`，消除 14.4.9 残留的 `1.0–1.6 cm` 手腕漂移。
- **活跃男主（`CustomDataInputCustomManager_PC`）胶囊发现与丝带/袖口避让**：在 `DiscoverVisibility`（每 0.5 秒）中自动识别场景内活跃的男主骨架，构建大腿/小腿及避开下体交互区的上躯干胶囊；在 [kafka-model-profile.json](source/kafka-model-profile.json) 中为卡芙卡登记 `RibbonChainRoots`（胸前丝带 `Ctr_TowelA/B_01` 与袖口垂带 `Ctr_L/R_SleeveE/F_01`）及 `CuffChainRoots`（喇叭袖口 `Ctr_L/R_SleeveA..D_01`）。垂带在前倾时按外向防穿胸重力自然下垂（`TryDrapeRibbon`），并与全部角色的裙摆/外套、卡芙卡喇叭袖口共同避开自身双腿与男主胶囊。
- **绑定自动诊断日志**：`BIND OK` 后自动写入 `BODY FIT`、`LIMB IK`、`PARTNER RIGS` 及 `LIVE RESIDUALS(m)`，并在 `SYNC` 日志持续汇总 `spineArcMaxDeg`、`clothPushed` 与 `partnerCapsules`。
- **14.4.9 实机证据与 14.4.10 待验证项**：14.4.9 实机日志确认小光（`21:23:37`，600 帧 `hips=0.000000`, `skirtPushed=4`）与卡芙卡（`21:23:58`，3000 帧 `hips=0.000000`, `armEndpointResidualMax=0.02993`）正常绑定运行，用户截图反馈卡芙卡跪姿中双手/袖口/胸前丝带与男主大腿穿模。14.4.10 已完成离线测试并通过 `Deploy.ps1` 安装，实机画面、日志与 F9 诊断待用户重启游戏确认。

## 身材比例适配与防穿模（14.4.9）

- **实时身高与无姿态依赖分段采样**：原游戏通过 `Animator` 参数 `Height`（`CustomDataInputCustomManager.BodyHeight`，对应 136–173 cm）驱动骨架比例，且男主互动动作按同身高对齐。14.4.9 在 [BodyFitRuntime.cs](source/BodyFitRuntime.cs) 与 [BodyFitMath.cs](source/BodyFitMath.cs) 中直接采集原生骨架相邻父子骨段的实时世界长度（脊柱链和、左右大腿/小腿、左右上臂/前臂、胯宽、锁骨链肩宽），全部与当前动作姿态无关，同时实时跟随不同角色存档和身高滑块变化；异常值自动回退到已验哈希的 `dummybone.prefab` 基准。骨骼轴向校准仍严格使用静态绑定姿势。
- **骨盆锚点改用 `ThighMid`**：小光 `hips` 与睦月 `lowerpart` 位于大腿枢纽下方 5.5–6.9 cm。14.4.9 改以左右大腿枢纽中点对齐原游戏左右大腿中点，消除旧版按 `Hips → Head` 缩放并硬贴 `Hips` 导致的躯干偏短 12%–15% 与下肢整体上移 4.4–5.9 cm；同时在 `CreateVirtualBones` 中将小光的 `shoulder.L/R` 挂到虚拟 `Spine2` 下，使肩部随上胸自然联动。
- **无剪切分段比例适配（头部不变形）**：根节点仅应用全局等比缩放 `RootScale`（按 `ThighMid→Head + Leg` 全身骨高匹配），所有骨骼保持原始 `localScale`（零非均匀缩放、零剪切、头部五官与表情 100% 不变形）。躯干、颈部、胯宽、肩宽、大腿、小腿、上臂、前臂按安全限幅（`0.85–1.18`，颈部 `0.90–1.12`，锁骨 `0.80–1.25`）调整子节点与沿骨轴投影的辅助/扭转/装饰子骨（如卡芙卡 `Skn_*_Twist`/`Pelvis`、睦月 `spine_03`/`neck_02`/`breast`/`Bracelets`）的 `localPosition`。F5 菜单提供 `身材分段比例适配` 与 `裙摆/外套腿部防穿模` 实时开关（默认均开启）。
- **全模型双臂+双腿端点 IK 与头部相对接触修复**：修复了旧版用 `GameHead.InverseTransformPoint → ModelHead.TransformPoint` 混用不同头骨局部坐标轴导致近头手腕偏转穿脸的问题，改用世界空间头手相对位移；将两骨 IK 推广到全部模型的双臂与双腿，并优先沿原生肘/膝弯曲平面求解、保留手腕与脚踝旋转。
- **裙摆/外套腿部胶囊防穿模**：基于配置中的 `SkirtChainRoots`（小光 9 链 36 骨 `qz*`、睦月 12 链 60 骨 `skirt*`、卡芙卡 6 链 32 骨 `Ctr_*_Coat*`），启动时按静态绑定间距自动校准单骨安全半径（站立静止零外鼓），每帧在腿部 IK 后用大腿/小腿胶囊将穿入裙骨沿腰侧外上方平滑推开，防止坐姿或抬腿时裙摆穿模或被压到腿底。
- **实机验证项**：退出重启游戏后分别切换小光、睦月、卡芙卡，核对 `BIND OK 22/22`、`SKIRT AVOIDANCE ready` 与 F9 中的 `BODY FIT`、`LIMB IK`、`LIVE RESIDUALS(m)`（检查 `headLocalScale=(1.0, 1.0, 1.0)` 及手脚/头部残差）；在不同身高角色、坐姿/抬腿及双人互动场景下视觉确认穿模改善，必要时用 F5 菜单开关即时对比，并按 F8 确认原角色完整恢复。

## 服饰穿脱

- `ImportedClothing` 只读取绑定角色的 `CosTopsStatus`、`CosBottomStatus`，状态 `1` 对应完整隐藏，状态 `2` 是原游戏的半脱变体。小光资源没有半脱变体，保留原形状。上装只控制 `bz` / `pb`，下装只控制 `YF.005`；按 F8 可用游戏原角色的完整穿脱。
- 已检查小光原始 VRM、同包 PMX 和转换后的 GLB。小光的 `YF` 是连体衣，独立 `body.001` 只有头颈以下、袖口和裙底的局部片段。`bs`、`st`、`xz` 同样替代了部分腿、手和脚的几何。睦月的 `身体` 主网格也在衣服覆盖处有缺口。要完整穿脱需有带独立完整身体的换装资源，不能直接隐藏这些网格。卡芙卡原有外套和眼镜开关沿用旧逻辑。
- 实机检查：切小光，操作游戏的上装、下装隐藏和恢复，查看肩臂、腰侧对应配件及 F9 的 `OUTFIT` 日志。确认连体衣、骨骼、表情和其他角色保持正常。

## 手指怎么绑定

- `22/22` 统计身体和手腕。两手各五根手指、每根三节，另记 `FINGERS BIND 30/30`。Soldier 的三个无权重末节可能被导入器剔除，其余指节照常驱动网格。
- 原生指节的静态数据来自同一份已验哈希的 DummyBone 资源；导入模型优先用蒙皮逆绑定矩阵，只有 Soldier 已确认无权重的末节可以补用静态导入姿势。`HandRig` 按指骨方向和掌面校准两个模型的骨轴，`FingerBinding` 将原生局部旋转增量传给目标指节，手部继续继承身体同步和睦月的手腕 IK。
- 实机验证：加载后查看 `FINGERS BIND`，找一段手部由张开到握拳的动画，近看拇指及其余手指，再用 F9 看 `FINGERS ... moved=`。没有手指动画的场景不会凭空生成手指动作。换模型再复查一遍。
- 14.4.7 小光实机记录 `FINGERS bound=30/30 moved=30`，用户确认手指正常。

## 原生眼睛残留怎么修

- 实际游戏程序集的 `RenderOverrideEye` 为前向和延迟渲染重建相机命令缓冲，分别调用 `drawOverrideEyeMat` 和 `drawSlefMat`。这两处直接提交 `DrawMesh` 或 `DrawRenderer`，不读取 `Renderer.enabled`，所以只隐藏 Renderer 无法挡住这层贴图。
- `InstallEyeDrawFilter` 给这两个方法加同一个过滤器。只有在替换模型可见且实际被绘制的眼部网格属于当前原生角色（在角色根下，或直接引用其骨骼）时跳过绘制。用绘制当下的引用判断，覆盖切场景后重新创建的眼睛部件。相机组件、原生 `OverrideEye` 的注册、眨眼和表情采样均保留。F8、切换、等待角色或卸载时停止过滤。
- 实机回归：到原来漏眼睛的场景加载小光，在同一视角检查叠影；眨眼确认替换模型表情仍同步；F8 检查原角色眼睛完整恢复。F9 日志应有 `EYE DRAW filter=True`、被拦截的原生网格路径和 `BIND OK 22/22`。还需切换一个模型或重新进入场景检查动态创建的眼睛。

## 骨骼怎么绑定

1. **保留原模型的蒙皮。** 本游戏自带的 TriLib 用 `AnimationType.Generic` 保留 `SkinnedMeshRenderer` 和绑定矩阵；设成 `None` 会丢失蒙皮。导入的 Animator 和 Animation 在显示前禁用，避免它们跟插件抢写骨骼。表情模型保持 `ImportBlendShapes=true`、`MergeVertices=true`、`OptimizeMeshes=false`。关闭 `MergeVertices` 曾让此版本 TriLib 处理 BlendShape 时失败。
2. **按语义配对 22 根骨骼。** [RigDefinition.cs](source/RigDefinition.cs) 定义原生骨名与关节拓扑，模型对应关系见 [小光](source/hikari-model-profile.json)、[睦月](source/mutsuki-model-profile.json)、[Kafka](source/kafka-model-profile.json) 配置。游戏内优先选择唯一活跃的 `CH_Prefub_A`，并核对 `HS_kiten/bip01` 层级；有多个候选时不随便选。小光缺少一个中间脊柱关节，在胸部和颈部之间插入虚拟 `Spine2`，保留颈部原来的世界变换。
3. **用静态绑定数据校准骨轴。** 原生侧用游戏 `modeldata` 中的 `dummybone.prefab`（验证资源哈希和骨骼路径）；导入侧从蒙皮逆绑定矩阵重建根空间姿势，虚拟关节和 Kafka 指定的非加权关节用已核对的静态姿势补齐。按骨段方向和解剖参考轴建立两套骨架的旋转转换。不要把按下 F7 时恰好播放的动画帧当绑定姿势，或直接照搬原生骨的四元数。
4. **先匹配整体大小，再解决手腕偏差。** 根节点统一乘以静态胯到头距离的比例，每帧把导入胯部对齐到原角色。模型保留原有骨骼局部位置和缩放，按层级同步旋转。整体缩放无法修复相对比例：睦月的前臂约为原骨架的 78%，上臂约 98%（整体缩放前）。只对睦月在手腕偏差明显或接近头部时混入双骨骼 IK；近头时追随头部局部轨迹，保留原臂长并限制目标在可达范围内。这能修正摸空或手腕落点偏差，不能阻止所有衣服和身体网格互穿。
5. **在最终动作之后同步。** 用 `LateUpdate` 同步，必要时在相机剔除前补采游戏后写入的 IK。保留原生 Animator 和表情数据，仅隐藏相应 Renderer。F8、换模型或角色消失时，恢复原渲染和剔除状态；重新绑定前重置根节点缩放，避免累乘。

## 过曝怎么修

- **先确认游戏实际用了什么材质。** 两个 GLB 都声明 `KHR_materials_unlit`，但游戏的 TriLib 实际分配了 `Standard` 和 `TriLib/StandardAlpha`。14.4.4 调用 `Shader.Find` 查无光照着色器失败，睦月 20 个材质实例全部退回旧着色器；写了换材质代码不等于实际换成功。小光还有部分材质的 `_EmissionColor` 非零。
- **14.4.5 的做法**在 [InjectorPluginV14.cs](source/InjectorPluginV14.cs) 的 `ReduceImportedExposure`。等导入材质就绪后，只遍历小光和睦月的导入网格，每个共享材质实例处理一次。沿用现有着色器，把原 `_Color` 的 RGB 乘 **0.5**，保留 alpha；关掉自发光、金属光泽，以及着色器支持的高光和环境反射。保留基色贴图、UV、透明混合、裁切和渲染队列。不要为修一个角色去改全场景曝光、灯光、Bloom 或原生角色材质。
- **把动作与材质分开处理。** 动作正常时，曝光修复只动导入材质。若又有摸空或穿模，先用同一动作检查原角色和替换角色的手腕端点与头部位置，再判断是静态比例差、后置 IK 还是网格碰撞。不要用改整体亮度或不断调根缩放来掩盖两类问题。

## 下次发布前照这几项检查

1. 用 [README](README.md#验证) 里的命令跑构建和与改动相关的离线检查。退出游戏再运行 `Deploy.ps1`，核对包与已安装 DLL 的哈希；要回退用 `Deploy.ps1 -Restore`。
2. 重启后用 F5 切小光、睦月。如需要，用 F7 绑定。核对 `BepInEx/model_injector_log14.txt` 中的版本、`Import ready`（分别 18、8 个蒙皮网格）和 `BIND OK 22/22`。在同一场景复查待机、摸头、抬臂，F8 确认可恢复原角色。F9 可记录实际材质和动作诊断。
3. 曝光改动要核对 `EXPOSURE model=... adjusted=20/20 rgbScale=0.5`，看 `IMPORTED MATERIAL` 里是否仍为原着色器、RGB 已降低、自发光为零、裁切/混合标记仍在。最后看脸、头发、腿部是否还有成片泛白，发丝和透明部件是否正常。只看到日志参数不能代替实际画面。

曝光修复证据：14.4.5 日志确认小光材质 **20/20** 应用、18 个蒙皮网格和 **22/22** 绑定，并有连续动画同步记录。睦月的 **22/22** 绑定有 14.4.4 日志；14.4.5 画面正常是用户反馈。旧版无光照尝试与动作修正见 [14.4.4 记录](validation/followup-14.4.4.md)。眼睛修复的验证进度见 [14.4.6 检查记录](validation/automated-checks.txt)。
