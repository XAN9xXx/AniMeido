# AniMeido

[![Platform](https://img.shields.io/badge/platform-Windows%20x64-0078D6)](https://animeido.com/)
[![License](https://img.shields.io/badge/license-AGPL--3.0-blue)](LICENSE.txt)

[官网下载](https://animeido.com/) · [GitHub Releases](https://github.com/XAN9xXx/AniMeido/releases) · [开发路线](ROADMAP.md) · [反馈问题](https://github.com/XAN9xXx/AniMeido/issues/new/choose)

## 功能

**今天与计划**：今日放送、未来七天、最近浏览，补番计划和提醒。

**放送日历与番剧库**：按星期浏览本季放送，番剧库支持季度、形态筛选和多种排序。

**我的番剧**：追番中、补番中、关注、已看完、弃番，不感兴趣或屏蔽；行内修改和批量操作。

**档案馆**：每部作品的长期笔记（支持 Markdown）、按时间记下的感想、观看时间线、截图和统计，导出年度回顾。

**本地推荐**：根据你的评分、状态和浏览记录在本机计算推荐，可手动纠正。

**搜索**：按作品名称、人物或标签查找番剧。

当前版本暂不提供在线播放。已有观看记录会保留。

[数据与隐私](docs-public/data-and-privacy.md)。

## 下载

**Windows x64 稳定版：3.0.0。** 可从[官网](https://animeido.com/)或 [GitHub Release](https://github.com/XAN9xXx/AniMeido/releases/tag/v3.0.0)下载安装包。已经在用 3.0.0 的用户不需要重新安装，后续更新可在应用内检查。

从 2.x 升级前请先退出旧版。第一次打开新版时保持联网，让新版匹配已有的追番记录。详见 [3.0.0 更新说明](docs-public/release-notes-3.0.0.md)。

## 开发路线

- **Windows 3.0.1（未发布）**：新增新番导视、系列关系树、音乐与曲目、人物与制作方搜索、参与专辑和应用内反馈。
- **Bangumi 插件 0.3.0（未分发）**：支持收藏和分集管理、手动导入和推送。最低主程序版本为 3.0.1，不随基础版预装。[插件说明](Plugins/AniMeido.Plugin.Bangumi/README.md)
- **Android（调试版）**：可从源码构建，尚未公开发行。默认打开「今天」，底栏最左侧是独立放送日历。「我的番剧」支持按名称、别名和状态离线筛选。补番计划可设置本机提醒；从「我的番剧」进入档案馆和数据管理。相册中主动分享的图片可关联作品，完整档案 ZIP 可用系统文件选择器导出和恢复。开发版可用 6 位码与 Windows 配对，通过 HTTPS 手动预览并同步追番标记和评分，不依赖 USB。

同步后端运行在雨云宿迁。已有 Android 0.1.0 签名包仍使用旧的本地同步入口；包含公网入口的客户端尚未分发。Windows、插件目录和 Android 官网交付延后，自定义布局暂缓。详见[开发路线](ROADMAP.md)。

路线的一部分依据来自 [2026 年 9 月用户问卷](docs-public/user-feedback-2026-09.md)：呼声最高的是电脑与手机同步。

## 参与

欢迎报告问题、提建议和提交 PR，请先看 [贡献指南](CONTRIBUTING.md)。

### 从源码构建

默认桌面入口是 `AniMeido.Desktop`，使用 Uno Skia 的 Win32 宿主。界面库为 `Plugins/AniMeido.Plugin.Base.Desktop`，Windows 截图和通知由 `AniMeido.Platform.Windows` 适配。在 Windows 上使用独立数据目录启动：

```powershell
dotnet build AniMeido.slnx -c Release
$env:ANIMEIDO_DATA_ROOT = 'D:\AniMeidoDev\uno-sandbox'
dotnet run --project AniMeido.Desktop/AniMeido.Desktop.csproj -c Release --no-build
```

打包与发布工具见 [Tools](Tools/README.md)。

Android 工程独立于 Windows 解决方案。使用 .NET 10 Android 工作负载、JDK 21 和 Android SDK 36 构建：

```powershell
dotnet build AniMeido.Mobile -c Debug -p:Platform=AnyCPU
```

如本机装有多套 SDK，在命令后追加 `"-p:JavaSdkDirectory=$env:JAVA_HOME" "-p:AndroidSdkDirectory=$env:ANDROID_HOME"`，并让这两个变量指向对应目录。安装文件为 `AniMeido.Mobile/bin/Debug/net10.0-android/com.animeido.mobile.debug-Signed.apk`，支持 arm64 和 x86_64。

## 许可证

[GNU Affero General Public License v3.0](LICENSE.txt)。番剧资料与图片版权归各自权利人所有。
