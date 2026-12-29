# AniMeido

[![Platform](https://img.shields.io/badge/platform-Windows%20x64%20%7C%20Android-0078D6)](https://animeido.com/)
[![License](https://img.shields.io/badge/license-AGPL--3.0-blue)](LICENSE.txt)

AniMeido 是一款本地优先的个人追番管理应用，用来整理正在追的番、安排补番计划，并把评分、感想和截图收进每部作品的档案。个人记录默认保存在本机。

[官网下载](https://animeido.com/) · [GitHub Releases](https://github.com/XAN9xXx/AniMeido/releases) · [开发路线](ROADMAP.md) · [反馈问题](https://github.com/XAN9xXx/AniMeido/issues/new/choose) · [数据与隐私](docs-public/data-and-privacy.md)

## 功能

### Windows 桌面版（3.0.1）

- **今天与计划**：查看今天和未来七天的放送安排，快速回到最近浏览的作品，为补番计划设置提醒。
- **新番导视与番剧库**：浏览当季新番并直接关注，按星期查看本季放送日历，或在番剧库按季度和作品形式筛选、排序。
- **作品详情、系列与音乐**：逐层展开前作、续作和番外关系树，查看片头曲、片尾曲与原声带的发行和署名信息，以及多平台综合评分。
- **我的番剧**：把作品标成追番中、补番中、关注、已看完、弃番或不感兴趣，也可屏蔽作品；列表内支持直接修改和批量操作。
- **档案馆**：用 Markdown 写长笔记，随时记录感想、保存截图，按时间线回看观看记录，查看统计并导出年度回顾。
- **本地推荐与搜索**：在本地根据评分、追番状态和浏览记录生成推荐；支持按番剧名称、标签、人物与制作方检索参与作品和专辑。
- **同步、插件与外观**：与 Android 端通过 6 位配对码手动同步标记和评分；支持在线插件目录和应用内反馈；提供 Fluent 11、Fluent 10 与暖纸三套视觉风格。

### Android 客户端（0.1.1）

- 包含「今天」、七日放送日历、搜索、离线书架筛选、补番计划与提醒、作品档案和相册分享存图。
- 支持通过系统文件选择器导出和恢复完整档案 ZIP，以及与 Windows 端手动同步标记和评分。

### 可选插件

- **[Bangumi 插件 0.3.0](Plugins/AniMeido.Plugin.Bangumi/README.md)**（待发布，需 Windows 3.0.1 及以上）：浏览和编辑 Bangumi 收藏与分集，逐项确认后手动导入或推送标记和评分。

> 在线播放目前暂停，原有观看记录仍保存在本机。

## 下载

- **Windows x64**：[3.0.1 安装包](https://dl.animeido.com/AniMeido_setup_3.0.1.exe) · [更新说明](docs-public/release-notes-3.0.1.md)
- **Android**：[官网下载](https://animeido.com/)（支持 arm64 和 x86_64）

已安装 Windows 3.0.0 的用户可在「设置 → 关于」检查更新。从 2.x 升级时请先完全退出旧版，首次打开新版时保持联网，让应用完成旧记录匹配。

## 开发进展

当前源码主干（`main`）正在准备下一版本，已完成的主要改动包括：双端观看习惯与单部作品偏好编辑和同步、基于个人偏好的新版推荐与推荐依据展示，以及桌面端拖放、过渡动画和书架加载优化。详细进度见 [开发路线](ROADMAP.md)。

## 参与与源码构建

欢迎报告问题、提建议或提交 PR，请先阅读 [贡献指南](CONTRIBUTING.md)。打包与发布脚本说明见 [Tools](Tools/README.md)。

### Windows 桌面端

桌面端入口为 `AniMeido.Desktop`（Uno Skia，Win32 宿主），业务页面在 `Plugins/AniMeido.Plugin.Base.Desktop`，Windows 截图和通知适配在 `AniMeido.Platform.Windows`。调试时请指定独立数据目录，避免改动日常追番记录：

```powershell
dotnet build AniMeido.slnx -c Release
$env:ANIMEIDO_DATA_ROOT = 'C:\AniMeidoDev\sandbox'
dotnet run --project AniMeido.Desktop/AniMeido.Desktop.csproj -c Release --no-build
```

### Android 客户端

Android 工程独立于 Windows 解决方案，需要 .NET 10 Android 工作负载、JDK 21 和 Android SDK 36：

```powershell
dotnet build AniMeido.Mobile -c Debug -p:Platform=AnyCPU
```

如本机装有多套 SDK，可追加 `"-p:JavaSdkDirectory=$env:JAVA_HOME" "-p:AndroidSdkDirectory=$env:ANDROID_HOME"`。生成的调试包位于 `AniMeido.Mobile/bin/Debug/net10.0-android/com.animeido.mobile.debug-Signed.apk`。

## 许可证

[GNU Affero General Public License v3.0](LICENSE.txt)。番剧资料与图片版权归各自权利人所有。
