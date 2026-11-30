<p align="center">
  <img src="assets/icons/SkinManager.svg" width="88" alt="SkinManager 图标" />
</p>

<h1 align="center">SkinManager</h1>

<p align="center">为 Windows 上的 Codex 桌面版制作、预览和管理皮肤。</p>

<p align="center">
  <a href="https://github.com/Nortea575/SkinManager/releases/latest">下载正式版</a> ·
  <a href="https://github.com/Nortea575/SkinManager/releases">查看全部版本</a> ·
  <a href="#快速开始">快速开始</a> ·
  <a href="https://blog.ancimen.top/?page_id=39">皮肤市场</a> ·
  <a href="CHANGELOG.md">更新日志</a> ·
  <a href="CHANGELOG.en.md">Changelog (English)</a>
</p>

SkinManager 让你为 Codex 桌面版更换背景、颜色与透明度，并在应用前预览效果。你可以从皮肤市场下载现成主题，也可以从一张图片或纯色背景开始，制作自己的皮肤。

**1.1.6 正式版**支持 Skin v2，同一款皮肤可包含浅色和深色外观。你也可以在关闭窗口后从托盘切换外观，或在管理器中查看市场公告。本版修复了新版 ChatGPT 模式下助手文字颜色未跟随皮肤的问题。[更新日志](CHANGELOG.md)

## 效果展示

![SkinManager 主界面：皮肤库、效果预览和连接控制](docs/images/manager.png)

在同一个窗口中管理皮肤、查看预览并选择应用目标。预览区会随窗口尺寸调整。

<details>
<summary>查看浅色与深色皮肤示例</summary>

| Ayanami · 浅色 | Saya · 深色 |
| --- | --- |
| ![Ayanami 浅色皮肤预览](docs/images/ayanami-light.png) | ![Saya 深色皮肤预览](docs/images/saya-dark.png) |
| 蓝白配色，默认面板透明度 75% | 墨蓝与浅绿配色，默认面板透明度 60% |

</details>

## 主要功能

- **皮肤管理**：搜索皮肤，直接拖动卡片调整顺序，导入文件夹或 ZIP，导出备份并删除不再使用的皮肤。
- **快速创作**：使用 PNG、JPG、JPEG 或 GIF 背景（保留 GIF 动画），也可从纯色或已有皮肤开始，调整整体配色、透明度、圆角与背景位置。
- **画布编辑**支持在预览中点选输入面板、侧栏或消息，直接调整所选组件的颜色、透明度和圆角。
- **自由调色**：通过色相环与饱和度、明度区域调整颜色，支持 HEX、RGB 和颜色透明度；实时预览，确认或取消整次调整。
- **精细编辑**：编辑组件及交互状态、浅深色变体和首页／对话场景，支持撤销与重做。
- **效果预览**：切换首页与对话场景、浅深色外观和侧栏，对照原生界面查看变化。
- **深浅切换**支持在应用后为双模式皮肤选择浅色、深色或跟随客户端。
- **透明度调整**：直接输入 0–100 的数值，也可跟随皮肤默认设置。
- **皮肤市场**：搜索、筛选和排序皮肤，下载安装；登录网站账号后，可在软件内投稿、点赞和评论。
- **连接与恢复**：启动调试版并等待连接就绪后自动应用；已有唯一可用调试实例时自动连接，多个实例可手动选择。普通 Codex 仍运行时可确认切换到调试模式。
- **设置页面**：通过顶部“常规／外观／兼容性”分类管理选项；可选择跟随系统、简体中文或 English，切换白昼／夜间外观，管理开机启动、上次皮肤自动应用，以及 Magpie 与 Codex 配置检测。界面语言仅影响 SkinManager；跟随系统时，中文 Windows 显示简体中文，其他语言显示 English。
- **软件更新**：自动检查和下载新版本，提示后由你点击安装；支持可选测试通道和离线历史更新日志。
- **系统托盘与公告**支持在关闭窗口后从托盘切换皮肤外观或恢复窗口，也可从顶部打开市场公告。

### 可视化制作器

在“整体”中选择背景，调整明暗、主色、面板透明度和圆角。启用“调整背景位置”后，在右侧预览中拖动图片安排构图。

在画布上点选输入面板、侧栏或消息，左侧会显示所选组件的表面颜色、填充透明度和圆角。调整时可即时预览，一次撤销可恢复整段滑块拖动。

![在 Ayanami 浅色预览中点选输入面板并调整其透明度](docs/images/editor-detail.png)

要让改动只在对话中生效，可在“写入范围”选择“仅对话”。每个属性旁会显示它是跟随整体还是单独设置。点击“恢复跟随”可移除当前范围的覆盖，点击“更多属性和状态”可进入精细编辑。

<details>
<summary>查看整体设置示例</summary>

![使用 Saya 深色背景调整整体配色、透明度、圆角和构图](docs/images/editor.png)

</details>

点击颜色块打开调色盘，拖动时可查看效果，点击“确定”应用此次调整。背景图片单文件上限为 32 MB。GIF 会在本地预览与原图查看中播放，皮肤库和市场列表使用静态封面。

### 皮肤市场

按最近更新或最多点赞排序，也可搜索名称、说明并筛选外观及标签。标签筛选在市场提供标签时显示。卡片和详情页均显示下载量。点击卡片进入详情，查看作者、完整介绍、版权与兼容要求，再点击“下载并安装”保存到皮肤库并选择应用。

市场中的图片用于展示封面，安装后可在本地皮肤库查看效果预览。

点击“登录”或“注册”，在软件内使用皮肤市场网站的账号。注册与找回密码沿用网站流程。登录后可在详情页点赞和发表评论；点击“上传皮肤”，可选择皮肤库中的作品或本地 ZIP，填写说明与授权信息后提交。普通账号的投稿和评论会按市场规则进入审核，软件会显示实际提交结果。

市场投稿需要至少一张背景图片。Skin v2 可以使用共用背景，也可以为每种外观指定图片。纯色皮肤可以在本地保存、应用和导出。

市场中的 Skin v2 皮肤需要 SkinManager **1.1.6** 或更新版本。SkinManager 1.1.6 也可以导入已有的 v1 皮肤。

![皮肤市场界面示例：登录注册、搜索和皮肤封面](docs/images/market.png)

皮肤通过市场独立下载，安装包不内置皮肤。

## 快速开始

### 运行要求

- Windows x64。
- 通过 Microsoft Store 安装的 Codex 桌面版。
- Microsoft Edge WebView2 Runtime，用于界面预览与市场账号登录。

安装包已包含所需的 .NET 运行时，无需另装 .NET SDK。

当前安装包未进行代码签名。

### 安装与应用皮肤

1. 打开 [GitHub Releases](https://github.com/Nortea575/SkinManager/releases)，选择正式版或测试版，下载 Windows x64 安装包并安装。
2. 打开“皮肤市场”下载皮肤，或通过“导入皮肤”导入已有文件夹或 ZIP。
3. 选择要使用的皮肤，点击“启动并应用”。管理器会等待调试连接就绪并应用所选皮肤；如果检测到已运行的普通版 Codex，可按提示确认退出该实例并切换到调试模式。
4. 应用双模式皮肤后，可在应用区选择“跟随客户端”“浅色”或“深色”。仅提供一种外观的皮肤会使用该外观。
5. 需要恢复原生外观时，点击“恢复原生”。

如果已有开启调试连接的 Codex，可通过“选择窗口”指定对应目标，也可在其中定位或退出实例。默认调试端口为 `9335`。

### 制作自己的皮肤

1. 点击“新建皮肤”，选择或拖入背景图片，也可以直接使用纯色背景。
2. 在“整体”选择浅色或深色，再调整主色、面板透明度和圆角。
3. 要为同一款皮肤制作另一种外观，点击“添加浅色外观”或“添加深色外观”。在精细编辑中选择对应的写入范围，调整这档的背景、颜色和组件。
4. 需要单独修改一个组件时，在右侧预览点选它，并在左侧调整对应属性。
5. 在底部填写名称，点击“创建皮肤”。新建皮肤使用 Skin v2。保存后可选择“导出 ZIP”备份或分享，或点击“前往投稿”准备提交市场。

想从已有作品开始，可在皮肤库选中皮肤，通过“更多 → 以此为基础创建”制作独立副本。副本保留来源皮肤的作者、图片和样式，保存时使用独立 ID。

作者与皮肤版本可在“精细编辑 → 基础 → 皮肤信息”中补充。要让组件样式只应用于浅色、深色、首页或对话，请使用编辑面板的“写入范围”。右侧预览选项用于查看不同外观和场景的效果。

### 界面语言

在“设置 → 常规”中选择“跟随系统”“简体中文”或“English”。跟随系统时，中文 Windows 使用简体中文，其他 Windows 显示语言使用 English。语言选择只影响 SkinManager，不会更改 Codex 语言；切换时会立即更新界面并保留当前编辑内容。

市场账号页面沿用网站语言，更新历史记录与安装器提示会使用界面语言。SkinManager 不会更改 Codex 的界面语言；如果旧版本设置的语言覆盖仍由管理器控制，管理器会恢复原值。

### Magpie

在“设置”的兼容选项中查看 Magpie 的安装、版本和运行状态。SkinManager 从自身启动调试版 Codex 时，可以正常使用 Magpie 网关模型。

Magpie 修改 `~/.codex/config.toml` 中的模型配置后启动普通 Codex。完成模型设置后，可在 SkinManager 点击“启动并应用”；如果普通 Codex 仍在运行，确认切换后由管理器正常退出该实例，再以调试参数启动、连接并应用皮肤。Magpie 自身继续运行，Codex 沿用已有模型配置。

设置页分别显示 Magpie 的运行信息和 Codex 配置文件是否可读取；配置文件可读取不代表已验证模型或网关连接。切换遇到退出未完成或进程身份变化时，可通过“选择窗口”检查后重试。

## 使用说明

### 皮肤保存与备份

皮肤保存在程序同路径的 `skin` 文件夹中，每款皮肤使用独立目录，包含 `skin.json` 和背景图片等资源。导入会复制完整皮肤包，导入后不依赖原文件所在位置；导出 ZIP 可用于备份和分享。

升级安装会保留皮肤库，卸载时可选择保留或删除。

直接拖动皮肤卡片调整顺序，重启后仍会保留。新导入或创建的皮肤追加到末尾，排序不会改写皮肤包。搜索期间暂停排序，清空搜索后即可继续调整。

### 管理器外观

在“设置”中选择夜间或白昼模式，即时切换并在重启后保留。此选项控制管理器窗口、菜单和提示，皮肤内容及预览外观继续按作品和预览选项显示。

### 系统托盘与公告

在“设置 → 常规”开启“关闭窗口时留在系统托盘”。关闭窗口后，单击托盘图标可切换所选皮肤的浅色和深色，或点恢复图标返回主窗口。右键托盘图标可退出管理器。

点击主窗口顶部的“公告”读取市场网站发布的信息。每次重新打开公告会读取一次。

### 透明度与预览

面板透明度可输入 `0–100`：`0` 为不透明，`100` 为完全透明。启用“跟随主题”时使用皮肤的默认值。

编辑皮肤时，预览使用草稿自身的透明度。要将改动保存到皮肤中，可在“整体”调整面板透明度，或点选组件单独设置填充透明度。

“背景明暗”调整图片遮罩，与面板透明度分别控制。管理页的手动应用透明度只影响预览与下一次应用，不会改写皮肤包。

预览使用静态示例界面与示例内容。实际效果可能随 Codex 版本和页面结构变化；发现异常时，请在反馈中注明所用版本和皮肤。无需预览时，可点击“关闭预览”释放资源并收起区域，再次打开会恢复当前皮肤或编辑草稿。

### 连接与更新

关闭 Codex 窗口后，程序可能仍驻留托盘。可通过“选择窗口”检查运行状态，或按主操作提示确认切换为调试版。只有确认目标是可连接的调试版 Codex 后，管理器才会发送皮肤脚本。

从托盘退出 Codex 后，管理器会自动更新连接状态。已有调试版会按实际监听的本机地址连接，支持 IPv4 与 IPv6；窗口列表中的调试版标记表示带有调试启动参数，连接状态会另行显示是否可用及不可连接的原因。活动会话会核验原有进程身份和监听归属，短暂探测无响应时继续保留已有连接。

关闭管理器后，皮肤连接可继续运行。点击“恢复原生”会移除皮肤。

在“版本与更新”中查看更新状态。下载完成不会立即安装，点击“安装更新”后才会开始；安装后需重新应用皮肤。

切换到“历史日志”可查看随当前版本附带的更新记录，无需联网。

“接收测试版更新”默认关闭。开启后会同时检查 GitHub 上版本高于当前版本的测试版与正式版，并在更新窗口标明测试版。开关会在重启后保留；关闭后恢复仅检查正式版，不会自动降级已安装的测试版。

## 从源代码构建

在 Windows 安装 .NET 9 SDK 后，从仓库根目录运行：

```powershell
dotnet restore .\SkinManager.sln
dotnet build .\SkinManager.sln -c Release --no-restore
```

<details>
<summary>构建安装包</summary>

还需安装 Inno Setup 6.7.4，并将 `ISCC.exe` 所在目录加入 `PATH`。在仓库根目录执行：

```powershell
dotnet publish .\src\SkinManager.Desktop\SkinManager.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\artifacts\publish\desktop
dotnet publish .\src\SkinManager.Agent\SkinManager.Agent.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\artifacts\publish\agent
.\build\Build-Installer.ps1
```

安装包输出到 `artifacts/release`。如果编译器未加入 `PATH`，可为 [build/Build-Installer.ps1](build/Build-Installer.ps1) 传入 `-CompilerPath` 参数指定 `ISCC.exe`。

</details>

## 反馈与贡献

欢迎通过 [GitHub Issues](https://github.com/Nortea575/SkinManager/issues) 反馈问题，或通过 **Pull Request** 贡献改进。登录皮肤市场账号后，可在软件内依次打开“提出建议 → 反馈”，或在网站“我的投稿”旁点击“反馈”，填写标题和内容。可附上一个不超过 5 MiB 的 PNG、JPEG 截图或 TXT、LOG 文本文件。邮件会附带账号信息和来源。软件内提交还会附上 SkinManager 版本，并使用账号邮箱作为回复地址。

反馈问题时，请提供 SkinManager 版本、Codex 版本、皮肤名称和复现步骤，便于定位。

## 作者与版权

作者：**Ancimen**。

SkinManager 免费分发。支持项目开发可访问[赞助页](https://blog.ancimen.top/?page_id=170)，或在软件内打开“提出建议 → 支持作者”。

官方皮肤由 Ancimen 发布，**保留所有权利**。第三方皮肤及素材遵循各自的授权声明。

管理器使用 [Space Grotesk](https://github.com/floriankarsten/space-grotesk) 显示英文与数字，使用 [Noto Sans SC](https://github.com/notofonts/noto-cjk) 显示中文；两者均采用 SIL Open Font License 1.1。授权全文见 [ThirdPartyNotices.txt](src/SkinManager.Desktop/ThirdPartyNotices.txt)，安装目录中也附有同名文件。

SkinManager 是独立项目，并非 OpenAI 官方产品。预览界面使用的 Codex CSS 与字体归各自权利方所有；安装器简体中文翻译来自 [Inno Setup Chinese Simplified Translation](https://github.com/kira-96/Inno-Setup-Chinese-Simplified-Translation)。
