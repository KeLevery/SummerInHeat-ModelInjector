# KK_399082：恋活角色卡导出清单

已读取 `E:/下载/KK_399082.png`。原文件未改动。PNG 结束后有恋活 `【KoiKatuChara】` 数据，卡内有 7 套坐标，保存时选中 `outfit0`。SHA-256：`68D77D075C6DB1BCF7A451F1CF21722B4653CC60AD7AD8F70A61F03F7D750F10`。

## 先还原卡面造型

以下是从卡的 Sideloader 记录读取的 Mod ID，用于对照恋活加载日志。Mod ID 可能与 `.zipmod` 文件名不同。

| 部位 | 卡内引用 |
| --- | --- |
| 头部 | `HeadMod` |
| 眼部与妆容 | `moderchan.CharamakerSupportMOD` |
| 上衣 | `Kafkamod_Cetol` |
| 下装和配件 | `[Makise]Kafka` |
| 鞋 | `anse_mary-jane_pumps_mod` |
| 身体材质细节 | `com.Blanketman.AdditionalSkinMod` |

该卡还保存了 MaterialEditor、骨骼调整（ABMX）和额外饰品数据。加载无报错后，仍要对照卡面确认外观。本表只列了复原 `outfit0` 时优先检查的依赖；其他坐标另有服装引用。

## 转换与验收

1. 在《恋活》加载角色卡，确认 `outfit0` 的脸、服装、鞋和配件。遇到缺件，先按日志补齐对应模组。
2. 通过 [KKBP 导出流程](https://kkbpwiki.github.io/) 把角色导入 Blender。保留完整身体，把上衣、下装、鞋和配件保留为独立网格；如源资源自带半脱形态，单独保留。不要将服装与身体合并。
3. 导出带骨架、蒙皮和贴图的 GLB，核对完整身体与独立服装网格，随后为 Summer in Heat 插件配置骨骼、服饰和表情映射。

当前状态：卡已验证，模组引用已读取。本机尚未安装《恋活》，还没有导出模型。
