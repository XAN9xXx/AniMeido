# 贡献指南

欢迎报告问题、提建议、改进文档和提交代码。

## 报告问题

请通过 [问题模板](https://github.com/XAN9xXx/AniMeido/issues/new/choose) 提交，尽量写清以下信息：

- 应用版本（可在设置页查看）和系统版本（Windows 或 Android）
- 如涉及插件，注明插件名称和版本
- 操作步骤、期望结果和实际结果

Windows 端可在「设置 → 数据管理」查看日志目录。附截图或日志前，请遮掉账号、路径里的用户名等个人信息。

## 提建议

可以先查看 [开发路线](ROADMAP.md)。提建议时重点说明你的使用场景和当前卡在哪一步。

## 提交代码

1. 小修复可直接提 PR；新功能或跨模块改动请先开 Issue 讨论范围。
2. 业务逻辑与存储放在 `Plugins/AniMeido.Plugin.Base.Core`，Uno 桌面页面放在 `Plugins/AniMeido.Plugin.Base.Desktop`；桌面外壳 `AniMeido.Desktop` 负责窗口、导航、应用设置和插件宿主。
3. 修改涉及插件协议、数据库结构或 Contracts 时，请在 PR 中说明兼容性和数据迁移影响。
4. 修改应用访问的网络地址或上传内容时，请同步更新 [数据与隐私](docs-public/data-and-privacy.md)。
5. PR 描述写清改了什么、为什么改、实际测试了哪些场景。

### 构建与测试

```powershell
dotnet build AniMeido.slnx
dotnet test AniMeido.slnx --no-build
```

完整解决方案构建和 `AniMeido.Tests` 需要 Windows。纯 `net10.0` 的业务核心 `AniMeido.Plugin.Base.Core` 及其测试可在 Linux 上单独构建和测试。

手动运行桌面端前请先设置独立数据目录：

```powershell
$env:ANIMEIDO_DATA_ROOT = 'C:\AniMeidoDev\sandbox'
dotnet run --project AniMeido.Desktop/AniMeido.Desktop.csproj
```

## 许可

提交的贡献按本仓库的 [AGPL-3.0](LICENSE.txt) 许可发布。
