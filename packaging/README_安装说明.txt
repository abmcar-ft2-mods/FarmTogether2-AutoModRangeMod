FarmTogether2.AutoModRangeMod 1.0.0 安装说明

适用范围

- 适配目标：Farm Together 2 Steam build 23821227。
- 前置组件：BepInEx Unity IL2CPP 6.0.0-be.755。
- GameAssembly.dll SHA-256：b2abb55931959cf78bcda22a606359b3344cd952aba05de69df1fd7cbada6e6b。
- global-metadata.dat SHA-256：b80a90c0681d404cec6f015eae9914c671297912ebf0aad7d8e27c68b7801d2d。

插件加载时会校验以上两个文件。两项指纹都匹配后，插件才会清理旧 Harmony patch 并安装本次 patch。
文件缺失、无法读取或指纹不符时，插件不会改动 Harmony 状态，运行时功能也不会启用。其他游戏二进制不受支持。

BepInEx 官方下载：
https://builds.bepinex.dev/projects/bepinex_be/755/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.755%2B3fab71a.zip

BepInEx 官方 IL2CPP 安装说明：
https://docs.bepinex.dev/master/articles/user_guide/installation/unity_il2cpp.html

安装

1. 把 BepInEx Unity IL2CPP 6.0.0-be.755 安装到 Farm Together 2 游戏目录。
2. 启动游戏一次，让 BepInEx 生成配置和 interop 文件，然后退出游戏。
3. 新建目录：
   <Farm Together 2>/BepInEx/plugins/FarmTogether2.AutoModRangeMod/
4. 把 FarmTogether2.AutoModRangeMod.dll 复制到该目录。
5. 启动游戏。指纹不匹配时，BepInEx 日志会记录兼容性错误，插件保持停用。

默认按键

- F10：开启或关闭扩大范围。
- 句点键 .（Period）：AutoModeRange 加 1。
- 逗号键 ,（Comma）：AutoModeRange 减 1。

范围

- AutoModeRange 只能取 0 到 4。
- 0：关闭扩大范围，保留游戏原本的拖拉机范围。
- 1：界面显示 3x3。
- 2：界面显示 5x5。
- 3：界面显示 7x7。
- 4：界面显示 9x9。

这些尺寸指以拖拉机为中心的方形区域。游戏原本已经选中的拖拉机地块会保留，即使地块落在该方形区域外。

SameTypeOnly

- 默认值为 false：范围内可兼容的可耕作地块都可能加入。
- 设为 true：新增地块通常须与拖拉机当前地块类型一致；当前地块是空地时，也允许加入已耕地。
- 在田地边缘开启后，可避免把旁边的草地加入本次操作，但混合地块上的范围可能变窄。

行为边界

- 自动拖拉机的工作范围会扩大；手动驾驶拖拉机时，选区预览和实际作业列表都可能扩大。
- 徒步操作不扩大范围。
- 回收操作不扩大范围。
- 游戏原本选中的拖拉机地块不会删除，只会加入符合条件的相邻地块。
- 围栏是严格边界：通往新增地块的两条直角路径都不能穿过围栏。
- 道路、建筑和水面不会加入选区；通往新增地块时，至少一条直角路径还须避开这些地块。
- 能识别当前操作时，新增地块会按操作类型筛选。
- 能读取当前工具时，新增地块还会交给游戏的逐地块兼容性检查。检查返回不兼容或抛出异常时，插件会排除该地块；异常日志会限制输出频率。

卸载

退出游戏后，删除以下文件即可：
<Farm Together 2>/BepInEx/plugins/FarmTogether2.AutoModRangeMod/FarmTogether2.AutoModRangeMod.dll

本项目是非官方社区 mod，与 Farm Together 2 的开发者或发行方没有隶属、合作或背书关系。
