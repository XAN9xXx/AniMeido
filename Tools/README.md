# Tools：构建、打包与本地服务工具

本目录包含 AniMeido 的插件打包、更新签名、桌面与 Android 发布辅助脚本，以及个人同步和反馈收件服务的源码。

PowerShell 脚本需要 **PowerShell 7（`pwsh`）或更高版本**。其中 `New-DevInstall.ps1` 和 `Publish-Release.ps1` 会在进程内加载 `net10.0` 程序集，需要 **PowerShell 7.6 或更高版本**。

## 脚本一览

| 工具 | 用途 |
| --- | --- |
| `pack-plugin.ps1` | 将插件构建产物打成 `.animeido-plugin` 包，并生成带 SHA-256 校验的 `plugin.json` |
| `pack-player-source.ps1` | 将播放源目录打成 `.animeido-source` 包 |
| `prepare-libmpv.ps1` | 下载并校验固定版本的 win-x64 `libmpv`（供维护 Player 源码时使用） |
| `New-DevInstall.ps1` | 生成带 Native AOT 启动器和独立数据目录的本地开发安装 |
| `Publish-Release.ps1` | 在本地生成 Windows 安装包、更新 ZIP 和更新清单 |
| `AniMeido.UpdateSigner/` | 离线密钥生成、更新清单生成/签名/验签及插件目录验签工具 |
| `website_version.py` | 校验公开安装包并更新官网版本清单（`version.json` / `android.json`） |
| `test-coverage.ps1` | 采集各测试项目的 Cobertura 覆盖率并按源码目录汇总 |
| `Measure-DesktopAcceptance.ps1` | 只读采样独立桌面窗口的 CPU、内存与可选帧间隔 |
| `PersonalSync/` | 设备同步服务源码、部署模板与本地联调测试 |
| `BangumiRelay/` | Bangumi OAuth 授权中转服务与出站 Worker（见 [BangumiRelay/README.md](BangumiRelay/README.md)） |
| `feedback/` | 基于 Python 3 标准库的本机反馈收件服务 |

## 本地开发安装与测试工具

### 生成带启动器的开发安装（New-DevInstall.ps1）

用于本地测试启动器切换、版本升级和回滚。脚本需要 Native AOT 的 C++ 工具链，并仅从本机 NuGet 缓存还原依赖。如果系统 PATH 找不到 `vswhere.exe`，先将 Visual Studio Installer 目录加入 PATH 再运行。

在仓库根目录执行（请使用空的安装目录和独立的绝对数据目录，避开正式安装目录和真实用户数据目录）：

```powershell
# 1. 创建初始开发安装
.\Tools\New-DevInstall.ps1 -Root <install-dir> -DataRoot <data-dir> -Version 3.0.1
& <install-dir>\Start-Dev.cmd

# 2. 加入待切换的新版本（-AsPending 要求版本号高于当前版本）
.\Tools\New-DevInstall.ps1 -Root <install-dir> -DataRoot <data-dir> -Version 3.0.2 -AsPending
& <install-dir>\Start-Dev.cmd

# 3. 模拟启动失败以测试自动回滚（可选）
.\Tools\New-DevInstall.ps1 -Root <install-dir> -DataRoot <data-dir> -Version 3.0.3 -AsPending -Broken
```

说明：

- 始终通过生成的 `Start-Dev.cmd` 启动，脚本会设置 `ANIMEIDO_DATA_ROOT`，让启动器、主程序和插件宿主读写独立目录；独立模式下不注册 Windows 通知身份。
- 加 `-UpdateTestSource` 会编入本地更新测试源（`UPDATE_TEST_SOURCE`），配合 `ANIMEIDO_UPDATE_TEST_ROOT` 指向本地 `win-x64/<channel>/` 目录，可在离线环境下测试更新流程。正式发布必须关闭该开关。
- 启动器日志位于 `<data-dir>\Roaming\logs\launcher.log`。

### 生成待确认测试数据（独立数据调试）

需要构造待确认记录测试库时，可将 `ANIMEIDO_PENDING_REVIEW_FIXTURE_DIRECTORY` 指向新目录的 `Roaming` 子目录并运行生成器，再以同一根目录启动桌面端：

```powershell
$env:ANIMEIDO_PENDING_REVIEW_FIXTURE_DIRECTORY = '<data-dir>\Roaming'
dotnet test .\AniMeido.Tests --no-restore --filter FullyQualifiedName~GenerateSyntheticPendingReviewDatabase
Remove-Item Env:ANIMEIDO_PENDING_REVIEW_FIXTURE_DIRECTORY

$env:ANIMEIDO_DATA_ROOT = '<data-dir>'
dotnet run --project .\AniMeido.Desktop\AniMeido.Desktop.csproj
```

调试本机番剧资料查询服务时，可在独立数据模式下设置 `ANIMEIDO_LOCAL_METADATA_PORT` 指向回环端口；图片仍走线上图片地址。

### 桌面窗口性能采样

在独立数据实例运行后，可按进程 ID 采样 CPU、内存及可选的 PresentMon 帧间隔数据：

```powershell
Get-Process AniMeido.App | Select-Object Id, MainWindowTitle
.\Tools\Measure-DesktopAcceptance.ps1 -ProcessId <PID> -Seconds 30 | Format-List
```

需要帧间隔统计时追加 `-PresentMonPath <PresentMon 可执行文件路径>`。工具为只读采样，CPU 的 100% 对应单个逻辑核。

### 测试覆盖率

依赖已还原后，在仓库根目录运行：

```powershell
pwsh -File .\Tools\test-coverage.ps1
```

默认采集核心、插件协议、更新、Bangumi 和 Windows 测试项目，加 `-IncludeDesktop` 可一并采集 Uno 离屏桌面测试。各项目独立生成 Cobertura 报告，输出到 `TestResults/coverage/<时间戳-GUID>/`，并在终端按源码目录汇总实际采样的非测试 C# 行覆盖率（无行数据的文件显示 `n/a`，不计入分母）。修改汇总脚本后可单独运行 `pwsh -File .\Tools\coverage\SourceCoverage.Tests.ps1`。

## 插件打包

- **Bangumi 插件**：见 [Plugins/AniMeido.Plugin.Bangumi/README.md](../Plugins/AniMeido.Plugin.Bangumi/README.md)。
- **Player 插件（已停用，仅保留源码）**：当前主程序不加载在线播放器。维护源码时可先运行 `pwsh -File .\Tools\prepare-libmpv.ps1` 下载固定版本的 `libmpv`，再执行：

```powershell
dotnet msbuild .\Plugins\AniMeido.Plugin.Player.Desktop\AniMeido.Plugin.Player.Desktop.csproj -restore -t:PackPlugin -p:Configuration=Release -p:Platform=x64
```

- **AI 插件（实验源码，未启用）**：不依赖 `libmpv`，将上述命令中的项目路径替换为 `.\Plugins\AniMeido.Plugin.AI\AniMeido.Plugin.AI.csproj` 即可。

打包时，插件 `.csproj` 中的 `<Version>`、`<PluginMinAppVersion>` 必须与同目录 `plugin.manifest.json` 保持一致。手动调用 `pack-plugin.ps1` 示例：

```powershell
.\Tools\pack-plugin.ps1 `
  -PluginDir <staged-plugin-dir> `
  -PluginId AniMeido.Plugin.Player `
  -DisplayName 在线播放器 `
  -Version 0.5.1 `
  -MinAppVersion 2.1.3 `
  -EntryAssembly AniMeido.Plugin.Player.dll `
  -ManifestTemplatePath .\Plugins\AniMeido.Plugin.Player.Desktop\plugin.manifest.json `
  -OutputPath .\artifacts\plugins\AniMeido.Plugin.Player-0.5.1.animeido-plugin
```

打包播放源目录示例：

```powershell
.\Tools\pack-player-source.ps1 `
  -SourceDir <source-dir> `
  -SourceId example.source `
  -DisplayName 'Example source' `
  -Version 1.0.0 `
  -EntryFile example.animeido-source.json `
  -OutputPath .\artifacts\sources\example.source-1.0.0.animeido-source
```

## 更新清单、插件目录与离线签名

`AniMeido.UpdateSigner` 使用 ECDSA P-256 / SHA-256 对清单原始字节离线签名（64 字节 P1363 签名）。常用命令：

```powershell
# 生成 PKCS#8 PEM 私钥与单行 SPKI Base64 公钥
dotnet run --project .\Tools\AniMeido.UpdateSigner -- keygen --private <private.pem> --public <public.txt>

# 根据更新 ZIP 生成清单（可重复 --url 添加镜像）
dotnet run --project .\Tools\AniMeido.UpdateSigner -- manifest `
  --zip .\AniMeido-<ver>-win-x64.zip `
  --version <ver> --channel stable `
  --url https://dl.animeido.com/updates/win-x64/stable/AniMeido-<ver>-win-x64.zip `
  --release-date 2026-12-30 --min-updatable-from 3.0.0 `
  --notes-file .\release-notes.txt --out .\release.json

# 生成 release.json.sig（覆盖已有签名需显式加 --overwrite）
dotnet run --project .\Tools\AniMeido.UpdateSigner -- sign --private <private.pem> --file .\release.json

# 校验更新清单签名与字段（preview 通道需传 --channel preview）
dotnet run --project .\Tools\AniMeido.UpdateSigner -- verify --public <public.txt> --file .\release.json --channel stable

# 校验在线插件目录（plugins/<channel>/catalog.json 与 .sig）
dotnet run --project .\Tools\AniMeido.UpdateSigner -- verify-catalog --public <public.txt> --file .\catalog.json --channel stable
```

退出码：`0` 成功、`1` 校验/签名/文件错误、`2` 参数错误。在线插件目录的每个条目包含 `id`、`name`、`description`、`version`、`minAppVersion`、可选 `maxAppVersion` 及 `package`（`urls`、`size`、`sha256`），部署时先上传插件包，再发布对应通道的 `catalog.json` 和 `.sig`。

## 发布构建

### Windows 发布（Publish-Release.ps1 与 Actions）

本地构建需要 PowerShell 7.6+、.NET 10 SDK、Native AOT C++ 工具链和 Inno Setup 6（可用 `-IsccPath` 指定 `ISCC.exe`），工作区须保持干净：

```powershell
pwsh -File .\Tools\Publish-Release.ps1 -Version <ver> -Channel stable -PrivateKey <private.pem> -Notes .\docs-public\release-notes-<ver>.md
```

产物生成在 `artifacts\release\<ver>\`，包括安装包 `AniMeido_setup_<ver>.exe`、更新包 `AniMeido-<ver>-win-x64.zip`、`release.json`（及 `.sig`），以及稳定版附带的旧客户端清单 `version.json`。传入 `-PrepareForSigning` 时跳过本地签名，供 CI 在独立签名任务中处理。

正式发布通过 GitHub Actions 手动运行 [Release to R2](../.github/workflows/release-to-r2.yml)（分支选 `main`）。工作流从 `Directory.Build.props` 读取 `AniMeidoVersion` 与对应的 `docs-public/release-notes-<ver>.md`，要求当前提交的 push CI 已通过；完成后自动上传 R2 并在稳定版公网下载核对无误后更新官网 `version.json`。

### Android 发布

在 `AniMeido.Mobile/AniMeido.Mobile.csproj` 中同时递增 `ApplicationDisplayVersion` 和 `ApplicationVersion`，等待 `main` 的 push CI 通过后，手动运行 [Release Android to R2](../.github/workflows/release-android-to-r2.yml)（分支选 `main`）。若提交相对父提交仅修改了该工作流文件，工作流会回查父提交的 push CI 状态。

本地构建未签名正式 APK（需 JDK 21、Android SDK 36 和 .NET 10 Android 工作负载）：

```powershell
dotnet build AniMeido.Mobile/AniMeido.Mobile.csproj -c Release -t:Package `
  -p:Platform=AnyCPU -p:ApplicationId=com.animeido.mobile -p:UseCurrentRuntimeIdentifier=false `
  "-p:AndroidSdkDirectory=$env:ANDROID_HOME" "-p:JavaSdkDirectory=$env:JAVA_HOME"
```

先对齐再签名（输出目录请放在仓库之外）：

```powershell
$raw = 'AniMeido.Mobile/bin/Release/net10.0-android/com.animeido.mobile.apk'
$aligned = Join-Path <out-dir> 'AniMeido-<ver>-android-unsigned-aligned.apk'
$apk = Join-Path <out-dir> 'AniMeido-<ver>-android.apk'
zipalign -P 16 4 $raw $aligned
apksigner sign --ks <keystore.p12> --ks-key-alias <alias> --v4-signing-enabled false --out $apk $aligned
apksigner verify --verbose $apk
zipalign -c -P 16 4 $apk
```

手动核对并更新本地官网仓库的 `android.json`（需先上传 APK 至公网下载地址）：

```powershell
python -B Tools/website_version.py promote-android <ver> $apk <website-repo>\android.json
```

## 本地服务与联调

### 个人同步服务（PersonalSync）

服务默认只监听 `127.0.0.1:18768`。运行本地联调脚本（会自动起临时服务与临时 SQLite 库）：

```powershell
dotnet restore AniMeido.Plugin.Base.Core.Tests
dotnet build Tools/PersonalSync
python -B Tools/PersonalSync/test_local.py (Resolve-Path Tools/PersonalSync/bin/x64/Debug/net10.0/PersonalSync.dll)
```

客户端默认连接公网 HTTPS 同步地址。本地联调时按平台切换：

- **Windows**：在独立数据目录下设置环境变量 `ANIMEIDO_SYNC_LOOPBACK=1`。
- **Android**：构建 Debug 包（`com.animeido.mobile.debug` 或 `com.animeido.mobile.recovery.review`）时传入 `-p:AniMeidoSyncLoopback=true`，并执行 `adb reverse tcp:18768 tcp:18768`。

如确需对公网入口执行临时空间测试，可在新终端设置 `ANIMEIDO_TEST_PUBLIC_SYNC=1` 后运行 `dotnet test AniMeido.Plugin.Base.Core.Tests --filter FullyQualifiedName~PublicDeviceSyncTests`（默认跳过）。

自托管参考：

- 发布命令：`dotnet publish Tools/PersonalSync -c Release -r linux-x64 --self-contained true`（上传 Linux 后需确保目录/可执行文件权限为 `0755`、普通文件为 `0644`）。
- 仓库提供 [systemd 单元](PersonalSync/animeido-personal-sync.service) 和 Nginx 示例配置（[限流](PersonalSync/deploy/nginx-limits.conf)、[反向代理](PersonalSync/deploy/nginx-location.conf)）。
- 服务端限制：最多 1024 个同步空间、每空间 16 台设备；6 位一次性配对码 5 分钟有效，全局最多 8 个活跃码；标记与评分合计、单部作品偏好各限 10,000 部，整份请求体上限 1 MiB。协议 2 客户端预览时请求 `GET state?protocol=2`，要求服务端同步支持协议 2；旧客户端仍可正常读写标记与评分，不会清空已保存的偏好。同步数据说明见 [数据与隐私](../docs-public/data-and-privacy.md#设备同步)。

### 本机反馈收件服务（feedback）

接收端只依赖 Python 3 标准库，默认监听 `127.0.0.1:18764`：

```powershell
python -B Tools/feedback/receiver.py --db <inbox-dir>/inbox.sqlite
```

独立数据模式下的桌面端会把反馈发往该本机地址（每分钟最多接收 5 条新反馈，同 ID 重试返回原回执编号）。查看收件摘要：

```sql
SELECT receipt, datetime(created, 'unixepoch', 'localtime') AS received,
       json_extract(payload, '$.category') AS category,
       json_array_length(payload, '$.attachments') AS files
FROM feedback ORDER BY created DESC;
```

运行接收端测试：`python -B -m unittest discover -s Tools/feedback`。将 `ANIMEIDO_TEST_FEEDBACK_PORT` 设为测试收件服务端口后，可运行 `dotnet test AniMeido.Desktop.Tests --filter FullyQualifiedName~DesktopFeedbackSubmissionTests` 验证桌面表单提交流程。
