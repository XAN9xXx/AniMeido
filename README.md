# AniMeido

[![Platform](https://img.shields.io/badge/platform-Windows%20x64-0078D6)](https://animeido.com/)
[![License](https://img.shields.io/badge/license-AGPL--3.0-blue)](LICENSE.txt)

[下载](https://animeido.com/) · [开发路线](ROADMAP.md) · [反馈问题](https://github.com/XAN9xXx/AniMeido/issues/new/choose)

## 功能

**今天与计划**：今日放送、未来七天、最近浏览，补番计划和提醒。

**放送日历与番剧库**：按星期浏览本季放送，番剧库支持季度、形态筛选和多种排序。

**我的番剧**：追番中、补番中、关注、已看完、弃番，不感兴趣或屏蔽；行内修改和批量操作。

**档案馆**：每部作品的长期笔记（支持 Markdown）、按时间记下的感想、观看时间线、截图和统计，导出年度回顾。

**本地推荐**：根据你的评分、状态和浏览记录在本机计算推荐，可手动纠正。

**搜索**：搜索作品，或按人物与制作方查找参与作品和有署名的专辑。

**3.0.1 开发版新增**：新番导视按原作类型分区、按各站想看人数合计排序；作品详情展示系列关系树、音乐资料与已有的收听入口。设置中可预览并提交反馈。

**可选外站账号**：[Bangumi 插件](Plugins/AniMeido.Plugin.Bangumi/README.md) 0.3.0 提供收藏管理和手动导入、推送。最低主程序版本为 3.0.1，不随基础版预装。首份在线目录尚未发布。

当前版本暂不提供在线播放。已有观看记录会保留。

[数据与隐私](docs-public/data-and-privacy.md)。

## 下载

Windows x64 安装包从[官网](https://animeido.com/)下载。正式版本以官网和 stable 更新清单为准，不需要到 GitHub Releases 寻找安装包。

## 开发路线

Windows 已迁移到 Uno/Skia，支持应用内更新。本地源码版本为 3.0.1。Android 调试版可从源码构建，尚未公开发行；手机标记只保存在本机。双端同步和自定义布局尚未交付。详见 [开发路线](ROADMAP.md)。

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
