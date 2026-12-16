# 为 SkinManager 添加应用目标

从 SkinManager 3.4.0 起，拓展市场打开时读取主分支上的 [extensions.json](https://github.com/Nortea575/SkinManager/blob/main/extensions.json)。每个额外的应用目标对应一个独立发布的 .NET 程序集。兼容接口 v1 的新目标只需发布 DLL 并更新目录。Codex 和 DeepSeek Harness 已随主程序提供，Harness 的客户端插件仍通过 `harness-v*` 发布。

## 实现接口

在 Windows 上使用 .NET 9 SDK，目标框架设为 `net9.0-windows`。引用 [SkinManager.Extensions](../src/SkinManager.Extensions/SkinManager.Extensions.csproj)，实现 [ISkinExtension](../src/SkinManager.Extensions/ISkinExtension.cs)。DLL 中应有且仅有一个具有公共无参构造函数的公开实现。使用宿主提供的 Core、Extensions 和框架程序集，将自己的资源嵌入 DLL。市场只分发一个 DLL。

[示例项目](../tests/fixtures/extensions/SampleTarget) 演示了生命周期、状态回执和离线预览。可按 [源码构建环境](../README.md#从源代码构建) 准备工具，在仓库根目录执行以下命令。

```powershell
dotnet build tests/fixtures/extensions/SampleTarget/SampleTarget.csproj -c Release
dotnet run --project tests/SkinManager.Extensions.Tests -c Release
dotnet run --project tests/SkinManager.Preview.Tests -c Release -- --extension-catalog-only
dotnet run --project tests/SkinManager.Preview.Tests -c Release -- --targets-only
```

示例在隔离目录中记录应用状态。实际拓展需要自己与目标客户端通信。

| 接口 | 用法 |
| --- | --- |
| `Id`、`Version` | 必须与在线目录完全一致，包括版本的第三段。 |
| `Initialize` | 每次加载时收到该拓展的独立数据目录。更新和重启时复用，保持初始化简短。 |
| `InstallAsync`、`UninstallAsync` | 用户确认安装或更新后调用安装方法，移除前调用卸载方法。遵守取消请求，自行处理对目标客户端的修改和失败回滚。更新成功才替换安装记录。旧实例释放时不会调用卸载方法，可实现 `IDisposable` 释放资源。 |
| `Inspect` | 快速判断目标是否可选。不可用时通过 `Detail` 说明启用步骤。 |
| `ApplyAsync`、`RestoreAsync`、`SetVolumeAsync` | 直接使用现有 `SkinPackage`。透明度为 0–100 或 `null`（跟随皮肤），音量为 0–1。返回本次请求的修订标识。 |
| `ReadState` | 返回连接状态、请求标识 `Revision` 和客户端已完成的 `AppliedRevision`。两者一致且已连接时显示已同步。恢复原生外观后将 `SkinId` 置空。 |
| `LoadPreview` | 返回含版本与脚本的 `ExtensionPreview`，或返回 `null` 使用带标注的 Codex 示意预览。 |

预览脚本在离线预览页注册 `window.__SKIN_MANAGER_PREVIEW__.render`，接收 `{ scene, appearance, sidebarVisible, language, style }`。支持重复渲染，未选择皮肤时 `style` 可为空。配色与组件的结构见 [SkinStyle](../src/SkinManager.Extensions/SkinStyle.cs)，图片和音频由宿主管理。

## 发布与上架

1. 确定长期使用的 `id`。使用 1–64 个小写英文字母、数字和分隔单词的单个连字符，不使用 Windows 设备名、`codex` 或 `harness`。版本号使用三段十进制整数。每次更新都要提高版本号。
2. 在 `Nortea575/SkinManager` 发布正式 Release，标签为 `ext-{id}-v{version}`，附件命名为 `skinmanager-{id}-{version}.dll`，大小不超过 16 MiB。发布时取消“设为最新版”，使用 GitHub CLI 时传入 `--latest=false`，让主程序更新通道继续指向桌面版。
3. 用 `Get-FileHash -Algorithm SHA256` 计算最终附件的摘要。核对可下载后，将下方示例中的字段换成实际值，加入主分支目录。每个 ID 保留一条记录。目录使用 UTF-8 JSON，大小上限 1 MiB。可选字段 `descriptionEn` 用于英文介绍。

```json
{
  "schema": 1,
  "extensions": [
    {
      "id": "example-target",
      "name": "Example",
      "description": "为 Example 桌面端应用皮肤。",
      "descriptionEn": "Apply skins to Example Desktop.",
      "version": "1.0.0",
      "apiVersion": 1,
      "minAppVersion": "3.4.0",
      "sha256": "<替换为 DLL 的 64 位十六进制 SHA-256>"
    }
  ]
}
```

4. 打开「拓展市场」或点击「刷新目录」，验证新装、从上一版本更新、重启、应用、恢复和移除。接口或最低程序版本不兼容时，市场会展示要求并禁用安装。移除目录条目不会卸载用户已安装的版本。

**信任边界**　浏览目录只下载元数据。确认安装后，宿主核对来源和 SHA-256，重启时再次核对已登记的 DLL。拓展在 SkinManager 进程内以当前用户权限运行。发布前应审查代码以及对目标客户端的修改。校验摘要只能确认文件与目录一致。
