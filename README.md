# AniMeido

[![Platform](https://img.shields.io/badge/platform-Windows%20x64%20%7C%20Android-0078D6)](https://animeido.com/)
[![License](https://img.shields.io/badge/license-AGPL--3.0-blue)](LICENSE.txt)

AniMeido 帮你整理正在追的番、安排补番计划，也能把评分、随手写下的感想和截图收进每部作品的档案。个人记录默认保存在本机。

[官网下载](https://animeido.com/) · [GitHub Releases](https://github.com/XAN9xXx/AniMeido/releases) · [开发路线](ROADMAP.md) · [反馈问题](https://github.com/XAN9xXx/AniMeido/issues/new/choose) · [数据与隐私](docs-public/data-and-privacy.md)

## Windows 稳定版功能

- **今天与计划**：查看今天和未来七天的放送安排，回到最近浏览的作品，给补番计划设个提醒。
- **放送日历与番剧库**：按星期查看本季放送，或在番剧库按季度、作品形式筛选和排序。
- **我的番剧**：把作品标成追番中、补番中、关注、已看完、弃番或不感兴趣，也可以屏蔽作品。列表里能直接修改，也能批量操作。
- **档案馆**：用 Markdown 写长笔记，随时记一条感想、存一张截图。沿着时间线回看自己的观看记录，还能查看统计、导出年度回顾。
- **本地推荐**：AniMeido 在本机根据你的评分、追番状态和浏览记录推荐作品。推荐不合口味时，可以手动调整。
- **搜索**：按名称查找番剧，或从作品详情点开标签、声优，看看还有哪些相关作品。

在线播放已暂停，原有观看记录仍保存在本机。

## 下载

**Windows x64**　[3.0.1 安装包](https://dl.animeido.com/AniMeido_setup_3.0.1.exe) · [更新说明](docs-public/release-notes-3.0.1.md)

**Android**　[官网下载](https://animeido.com/) · 支持 arm64 和 x86_64，APK 由[独立工作流](.github/workflows/release-android-to-r2.yml)签名发布。

从 2.x 升级时，先退出旧版。第一次打开新版时保持联网，让 AniMeido 把已有的追番记录与作品匹配起来。已安装 Windows 3.0.0 的用户可在「设置 → 关于」检查更新。

## 开发路线

- **[Windows 3.0.1](docs-public/release-notes-3.0.1.md)**：新增新番导视、系列关系树、人物与制作方搜索、参与专辑、公网设备同步、在线插件目录和应用内反馈。作品详情已展示音乐发行和署名；新版资料上线后，还会列出曲目和收听链接。
- **[Bangumi 插件 0.3.0](Plugins/AniMeido.Plugin.Bangumi/README.md)**：可管理收藏和分集，手动导入或推送标记和评分。插件单独发布，需要 Windows 3.0.1 或更高版本。
- **Android 0.1.1**：打开应用先看到「今天」，底栏最左侧是放送日历。在「我的番剧」里可离线按名称、别名和状态筛选，也能进入档案馆和数据管理。你可以设置补番提醒，把相册分享的图片关联到作品，并通过系统文件选择器导出和恢复完整档案 ZIP。

[9 月问卷](docs-public/user-feedback-2026-09.md)里，大家最想要的功能是电脑和手机同步。Windows 3.0.1 和 Android 0.1.1 可用 6 位配对码连接，预览差异后手动同步标记和评分，并通过 HTTPS 传输。

如果手机上装过签名不同的测试版，请先在「数据管理」中导出完整档案。正式 APK 不能直接覆盖这些测试包。

## 参与

欢迎报告问题、提建议和提交 PR，请先看 [贡献指南](CONTRIBUTING.md)。

### 从源码构建

Windows 桌面用 `AniMeido.Desktop` 启动（Uno Skia，Win32 宿主）。页面和控件在 `Plugins/AniMeido.Plugin.Base.Desktop`，截图与通知由 `AniMeido.Platform.Windows` 适配。调试时请指定独立数据目录，避免改动日常使用的追番记录：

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

如本机装有多套 SDK，在命令后追加 `"-p:JavaSdkDirectory=$env:JAVA_HOME" "-p:AndroidSdkDirectory=$env:ANDROID_HOME"`，并确保这两个变量指向目标目录。生成的安装包是 `AniMeido.Mobile/bin/Debug/net10.0-android/com.animeido.mobile.debug-Signed.apk`，支持 arm64 和 x86_64。

## 许可证

[GNU Affero General Public License v3.0](LICENSE.txt)。番剧资料与图片版权归各自权利人所有。
