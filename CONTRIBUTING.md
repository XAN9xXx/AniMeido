# 贡献指南

感谢你愿意帮助 AniMeido。报告问题、提建议、改文档和提交代码都欢迎。

## 报告问题

请用 [问题模板](https://github.com/XAN9xXx/AniMeido/issues/new/choose) 提交，并写清楚以下几点：

- 应用版本（在设置页可以看到）和 Windows 版本
- 涉及插件时，注明插件名称和版本
- 操作步骤、你期望的结果和实际看到的结果

在「设置 → 数据管理」里可以查看日志位置。附截图或日志前，请遮掉账号、路径里的用户名等个人信息。

## 提建议

可以先看看[开发路线](ROADMAP.md)。提建议时，告诉我们你想做什么、卡在哪一步。比如，你希望在补番时设置提醒，还是想在开播前收到通知？

## 提交代码

1. 小修复可以直接提 PR。新功能或跨模块改动，请先开 Issue 讨论范围。
2. 业务逻辑与存储写在 `Plugins/AniMeido.Plugin.Base.Core`；Uno 页面写在 `Plugins/AniMeido.Plugin.Base.Desktop`。桌面外壳 `AniMeido.Desktop` 负责窗口、导航、应用设置和插件宿主。
3. 改动涉及插件协议、数据库结构或 Contracts 时，请在 PR 里说明兼容性和数据迁移影响。
4. 改动应用访问的网络地址或上传内容时，请同步更新 [数据与隐私](docs-public/data-and-privacy.md)。
5. PR 描述请写清：改了什么、为什么改、实际测试了哪些场景。

### 构建与测试

```powershell
dotnet build AniMeido.slnx
dotnet test AniMeido.slnx --no-build
```

完整解决方案构建和 `AniMeido.Tests` 需要 Windows。业务核心 `AniMeido.Plugin.Base.Core` 及其测试使用纯 `net10.0`，可以在 Linux 上单独构建和测试。

需要运行应用时，先设置独立数据目录：

```powershell
$env:ANIMEIDO_DATA_ROOT = 'D:\AniMeidoDev\sandbox'
dotnet run --project AniMeido.Desktop/AniMeido.Desktop.csproj
```

## 许可

提交的贡献按本仓库的 [AGPL-3.0](LICENSE.txt) 许可发布。
