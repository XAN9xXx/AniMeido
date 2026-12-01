# Tools：插件打包与发布辅助脚本

本目录的脚本都需要 **PowerShell 7（`pwsh`）**。Windows 自带的 Windows PowerShell 5.1 不支持脚本中用到的 .NET API，
脚本开头的 `#Requires` 会让不满足版本要求的 PowerShell 直接拒绝运行，而不是执行到一半出错。

`New-DevInstall.ps1` 和 `Publish-Release.ps1` 会在 PowerShell 进程内加载 net10.0 的更新核心，
因此需要 **PowerShell 7.6 或更高版本（基于 .NET 10）**；仅安装 .NET 10 SDK 不会升级旧版 PowerShell 的运行时。

`refactor/` 是本地的历史排查资料，被 `.gitignore` 忽略，不随仓库分发。

| 脚本 | 作用 | 由谁调用 |
| --- | --- | --- |
| `pack-plugin.ps1` | 把插件构建输出打成 `.animeido-plugin` 包（ZIP，内含带 SHA-256 的 `plugin.json` 清单） | Player / AI 项目的 `PackPlugin` 构建目标自动调用，也可手动调用 |
| `prepare-libmpv.ps1` | 下载并校验固定版本的 libmpv，放到 Player 插件的 `runtimes\win-x64\native\` | 维护者手动执行；打包 Player 前执行一次即可 |
| `pack-player-source.ps1` | 把一个播放源目录打成 `.animeido-source` 包 | 手动调用 |

## 用本机 metadata 验收作品详情

先启动查询服务并让它监听回环地址。在启动桌面端的同一个 PowerShell 窗口里，将 `ANIMEIDO_DATA_ROOT` 设为专用的绝对路径，将 `ANIMEIDO_LOCAL_METADATA_PORT` 设为本机查询服务的端口。使用新的独立目录可避免命中上一版的作品详情缓存。图片仍取自既有图片服务。正常数据目录不读取这个端口设置。

## 本机反馈收件箱

在仓库根目录运行下面的命令。接收端只用 Python 3 标准库，只监听本机；SQLite 文件请放在独立目录，避开个人追番数据库和仓库。按 Ctrl+C 停止。

```powershell
python -B Tools/feedback/receiver.py --db D:/AniMeidoDev/feedback-local/inbox.sqlite
```

用独立数据根启动桌面端，在「设置 → 问题与建议」提交。每分钟最多收五条新反馈，原样重试返回原编号。没有附件下载接口。可用 SQLite 查询收件情况，无需展开正文或附件：

```sql
SELECT receipt, datetime(created, 'unixepoch', 'localtime') AS received,
       json_extract(payload, '$.category') AS category,
       json_array_length(payload, '$.attachments') AS files
FROM feedback ORDER BY created DESC;
```

运行接收端测试：`python -B -m unittest discover -s Tools/feedback`。将 `ANIMEIDO_TEST_FEEDBACK_PORT` 设为**独立测试收件箱**的端口，再运行 `dotnet test AniMeido.Desktop.Tests --filter FullyQualifiedName~DesktopFeedbackSubmissionTests`，可让 Uno 表单测试向该收件箱提交两条合成反馈。

## Android 官网 APK：本地准备

在仓库根目录用 JDK 21、Android SDK 36 和 .NET 10 Android 工作负载构建未签名候选。正式包名与调试／隔离包分开。不要用 Debug 的依赖还原结果跳过 Release 还原。

```powershell
dotnet build AniMeido.Mobile/AniMeido.Mobile.csproj -c Release -t:Package `
  -p:BuildingInsideVisualStudio=true -p:BuildProjectReferences=true `
  -p:ApplicationId=com.animeido.mobile `
  "-p:AndroidSdkDirectory=$env:ANDROID_HOME" "-p:JavaSdkDirectory=$env:JAVA_HOME"
```

此组合使用 SDK 的打包目标，不走命令行构建默认的调试密钥签名。产物是 `AniMeido.Mobile/bin/Release/net10.0-android/com.animeido.mobile.apk`。不要把这个未签名文件、隔离验收包或调试签名包上传官网。

正式分发由维护者操作：先用 [zipalign](https://developer.android.com/tools/zipalign) 对齐，再用 [apksigner](https://developer.android.com/tools/apksigner) 在本机签名并验证。新版本提高 Android 版本号，用同一正式包名和签名做覆盖安装，核对原有档案与设备连接仍可使用，再发布。正式密钥、密码和个人备份不放进仓库。

## 双端个人同步：本地联调

在仓库根目录运行。服务只监听 127.0.0.1，脚本自建临时服务库和两份临时个人库，不需要手机或真实凭证。

```powershell
dotnet restore AniMeido.Plugin.Base.Core.Tests
dotnet build Tools/PersonalSync
python -B Tools/PersonalSync/test_local.py (Resolve-Path Tools/PersonalSync/bin/x64/Debug/net10.0/PersonalSync.dll)
```

脚本检查单次配对、半分评分、取消标记、冲突选择、旧预览、服务重启和断开。Windows 隔离数据目录配合 `ANIMEIDO_SYNC_LOOPBACK=1` 才走本地；Android 须为独立 Debug 包（`com.animeido.mobile.debug` 或 `com.animeido.mobile.recovery.review`）并显式传 `-p:AniMeidoSyncLoopback=true`，再用 `adb reverse tcp:18768 tcp:18768`。否则两端走公网 HTTPS。本地测试凭证及基线保留在原处，不能拿到公网使用。

### 雨云宿迁同步后端

公网入口为 `https://api.animeido.com:38443/personal-sync/v1/`。这里复用现有 TLS 证书，**只共用 nginx，不共用资料库或 Debian 隧道**。服务只监听宿迁的 `127.0.0.1:18768`。手机端从「我的番剧 → 设备同步」进入，Windows 从「设置 → 数据管理 → 配对与同步」进入。

- 程序：`dotnet publish Tools/PersonalSync -c Release -r linux-x64 --self-contained true`；安装到 `/opt/animeido-personal-sync/releases/<版本>`，用 `current` 指向该目录。Windows 上传的程序文件要恢复 Linux 权限：目录 0755、普通文件 0644、入口程序 0755，均由 root 拥有；不要直接使用归档内的权限。
- 服务：[systemd 单元](PersonalSync/animeido-personal-sync.service) 安装为 `animeido-personal-sync.service`。SQLite 位于 `/var/lib/animeido-personal-sync/sync.sqlite`；目录 0700，不对外提供文件。同步只保留当前状态，不是异地备份。
- nginx：[限流配置](PersonalSync/deploy/nginx-limits.conf) 放在 `/etc/nginx/conf.d/personal-sync-limits.conf`；[路径配置](PersonalSync/deploy/nginx-location.conf) 放在 `/etc/nginx/snippets/animeido-api.d/personal-sync.conf`。更新或重新下发 metadata 的 nginx 模板时，**在 `api.animeido.com` 的 TLS server 内保留 `include /etc/nginx/snippets/animeido-api.d/*.conf;`**，不加到 img 站点。先 `nginx -t`，再 reload。
- 无凭证检查：对公网前缀下的 `state` 发 GET，应返回 `401` 和 `Cache-Control: no-store`；`404` 优先检查 nginx include，`502` 检查回环服务。当前限制为每空间 16 台设备、服务最多 1024 个空间；6 位配对码单次可用，5 分钟失效，活跃码和兑换频率均有限制。最后一台设备主动断开后删除服务上的空间。
- 公网合成验收只在明确需要时运行：在一个新的 PowerShell 进程设置 `ANIMEIDO_TEST_PUBLIC_SYNC=1`，运行 `dotnet test AniMeido.Plugin.Base.Core.Tests --filter FullyQualifiedName~PublicDeviceSyncTests`。它会在公网创建临时空间、确认合成的标记和评分、撤销设备并断开清理，默认测试不会触网。
## 独立桌面窗口性能验收

保持窗口大小、缩放、字体和数据不变。每次采一个场景：设置页静置、连续滚动或切换筛选、回设置页静置。静置对照使用相同时长。

```powershell
Get-Process AniMeido.App | Select-Object Id, MainWindowTitle
.\Tools\Measure-DesktopAcceptance.ps1 -ProcessId (Read-Host '独立窗口的进程 ID') -Seconds 30 | Format-List
```

需要帧数据时追加 `-PresentMonPath <PresentMon 命令行程序的绝对路径>`。工具只读指定进程，只输出到终端。内存分为专用工作集与专用提交量。CPU 的 100% 对应一个逻辑核。帧间隔按交换链分别统计；最长间隔对应的 CPU 是同一采样时段的均值。静置时应用可能不提交画面。

## 打包 Player 插件

在线播放器已暂停提供。以下命令留作维护参考，当前不分发 Player 包，也不把实际播放列为发布验收项。

默认解决方案不构建新旧 Player，也不运行其播放、播放源、libmpv 和插件包专用测试。基础版仍测试旧 Player 停用、个人数据保留，以及通用插件宿主的启动和退出。CI 使用同一解决方案。

1. 首次打包前准备 libmpv（需要网络和 7-Zip；libmpv 不入库，由脚本按固定版本和 SHA-256 下载）：

   ```powershell
   pwsh -File .\Tools\prepare-libmpv.ps1
   ```

2. 构建并打包：

   ```powershell
   dotnet msbuild .\Plugins\AniMeido.Plugin.Player.Desktop\AniMeido.Plugin.Player.Desktop.csproj -restore -t:PackPlugin -p:Configuration=Release -p:Platform=x64
   ```

   输出：`artifacts\plugins\AniMeido.Plugin.Player-<版本>.animeido-plugin`。同名文件会先被删除再重新生成。

AI 插件（`AniMeido.Plugin.AI`）是保留的实验源码，默认不启用；需要时把上面命令中的项目路径换成 AI 插件即可，它不依赖 libmpv。

插件包的版本号和最低 App 版本取自插件 csproj 中的 `<Version>` 和 `<PluginMinAppVersion>`。
插件目录下 `plugin.manifest.json` 的 `version`、`minAppVersion` 必须与之一致，否则 `pack-plugin.ps1` 会拒绝打包；升级插件版本时两处一起改。

## 手动调用 pack-plugin.ps1

适用于不经过 MSBuild、直接打包一个已准备好的插件目录：

```powershell
.\Tools\pack-plugin.ps1 `
  -PluginDir .\artifacts\PlayerPlugin `
  -PluginId AniMeido.Plugin.Player `
  -DisplayName 在线播放器 `
  -Version 0.4.0 `
  -MinAppVersion 1.4.0 `
  -EntryAssembly AniMeido.Plugin.Player.dll `
  -ManifestTemplatePath .\Plugins\AniMeido.Plugin.Player\plugin.manifest.json `
  -OutputPath .\artifacts\AniMeido.Plugin.Player-0.4.0.animeido-plugin
```

示例中的版本号仅作说明，不是当前发布版本。

## 打包播放源

```powershell
.\Tools\pack-player-source.ps1 `
  -SourceDir .\MySource `
  -SourceId example.source `
  -DisplayName 'Example source' `
  -Version 1.0.0 `
  -EntryFile example.animeido-source.json `
  -OutputPath .\artifacts\sources\example.source-1.0.0.animeido-source
```

## 测试覆盖率（无通过门槛）

已有依赖还原完成后，在仓库根目录执行：

```powershell
pwsh -File .\Tools\test-coverage.ps1
```

脚本通过现有 Microsoft.NET.Test.Sdk 17.8.0 的 Code Coverage 采集器和根目录 `coverage.runsettings`，
分别构建并运行两个测试项目（`--no-restore`，不联网、不安装包或工具）。输出位于已忽略的
`TestResults/coverage/<时间戳-GUID>/<测试项目>/`，打印各产品程序集的 Cobertura 行/分支覆盖率。
两个项目不合并；未采集到的程序集明确列为 `not collected`，不当作 0%。
PluginHost 为单独进程，单元测试不运行它，因而本配置不采集它。测试或采集/报告失败返回非零退出码。

## 安装与安全说明

插件包在 AniMeido 的"应用设置"页安装；安装或更新后，在设置中重新加载可选插件宿主即可生效，不需要重启主程序。

AniMeido 插件与应用本身拥有相同的本地权限。插件包没有发布者签名，只应安装来源可信的插件。
清单中的哈希只能发现打包后或安装后的意外损坏，不能证明插件由谁制作。

## 应用更新清单与离线签名（AniMeido.UpdateSigner）

工具只处理本地文件，**不会上传任何文件，也不会发出 HTTP 请求**。生产私钥保留离线备份；发布工作流的签名任务使用受限环境密钥。签名为 ECDSA P-256 / SHA-256，
对 release.json 原始字节签名，使用固定 64 字节 P1363 格式；修改空白或换行也必须重新签名。

以下命令在仓库根目录执行（示例版本和地址不代表当前发布）：

```powershell
# 生成 PKCS#8 PEM 私钥与单行 SPKI Base64 公钥；任一目标已存在就拒绝
dotnet run --project .\Tools\AniMeido.UpdateSigner -- keygen --private E:\OfflineKeys\update.pem --public .\update-public.txt

# 根据完整 ZIP 生成清单；可重复 --url 添加镜像
dotnet run --project .\Tools\AniMeido.UpdateSigner -- manifest --zip .\AniMeido-2.3.0-win-x64.zip --version 2.3.0 --channel stable --url https://dl.animeido.com/updates/win-x64/stable/AniMeido-2.3.0-win-x64.zip --release-date 2026-11-01 --min-updatable-from 2.2.0 --notes-file .\release-notes.txt --out .\release.json

# 输出 release.json.sig；默认拒绝覆盖，重新签名时须明确加 --overwrite
dotnet run --project .\Tools\AniMeido.UpdateSigner -- sign --private E:\OfflineKeys\update.pem --file .\release.json

# 验签后再校验 JSON，输出版本与通道；--public 也可直接传 SPKI Base64
dotnet run --project .\Tools\AniMeido.UpdateSigner -- verify --public .\update-public.txt --file .\release.json --channel stable
```

省略 --min-updatable-from 时使用 0.0.0，省略 --notes-file 时说明为空；
verify 省略 --channel 时按 stable 校验，预览版必须传 --channel preview。
manifest 的输出文件也拒绝覆盖。退出码：0 成功、1 校验/签名/文件操作失败、2 参数错误。
生产公钥由维护者于 2026-10-04 生成并提供，内置于 `AniMeido.Updates/UpdateTrustedKeys.cs` 的
`#if UPDATE_TEST_SOURCE` 之前，因此所有构建都包含它。生产私钥的使用范围见下方发布顺序。
普通构建只含生产公钥；测试源构建另加本地测试公钥，绝不能正式分发。

## U2 开发安装与版本回滚验收（New-DevInstall.ps1）

这是供维护者**手动验收**的安装结构，不是 Inno 安装包，也不创建快捷方式/卸载登记。
启动器是 Native AOT 程序，安装根同时放置 AniMeido.exe 与 e_sqlite3.dll；后者用于读取恢复数据的实际 SQLite 版本，不从 app-* 目录借用。
需要本机缓存中已有 App 和 win-x64 Native AOT 发布依赖，以及 Native AOT 所需的 C++ 工具链。
若启动器发布报 `'vswhere.exe' 不是内部或外部命令`（本机 VS 18 的环境脚本按 PATH 查找 vswhere），先执行 `$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;" + $env:PATH` 再运行脚本。
脚本只从本机 NuGet 缓存还原，不下载缺失依赖；缺失时停止，不替换 `state.json`。

**验收请指定 `-DataRoot`，并通过生成的 `Start-Dev.cmd` 启动。**
数据分别映射到 `<DataRoot>\Roaming`、`Local`、`Pictures`；Launcher、App、PluginHost 和内置插件共用同一规则。
变量未设置时所有默认路径保持不变；直接双击 Launcher 不会读取 Start-Dev.cmd 里的设置。
独立根必须是普通绝对路径，不能位于真实 Roaming/Local 数据和 `%LOCALAPPDATA%\Programs\AniMeido` 中；路径不能含 junction/符号链接，也不能是文件。无效值直接报错退出，绝不回退。
注册表偏好、通知身份和安装登记不隔离。验收前请退出使用同一开发安装的 AniMeido/PluginHost。
不要使用 Program Files、`%LocalAppData%\Programs\AniMeido` 或真实用户数据目录作为 `-Root`。
新根必须为空，版本目录已存在则拒绝；已有安装必须加 `-AsPending`，让启动器负责切换。
失败的发布暂存目录会保留，检查后由维护者自行清理，不自动覆盖。

在仓库根目录打开 PowerShell 7，下面版本均为**示例**（验收时替换成递增的合法 SemVer）：

```powershell
# 1. 建立第一版，App 按现有 win-x64 profile 自包含发布（包含 PluginHost）
.\Tools\New-DevInstall.ps1 -Root D:\AniMeido-U2-Dev -DataRoot D:\AniMeidoDev\u2 -Version 2.2.0
& D:\AniMeido-U2-Dev\Start-Dev.cmd
# 数据库完成初始化且主窗口 Activate 后，state.json 的 currentHealthy 应为 true
# 关闭主程序（若驻留托盘，请用“退出”，不是仅关闭窗口）

# 2. 加入新版本；此时只设 pending，current 仍为 2.2.0
.\Tools\New-DevInstall.ps1 -Root D:\AniMeido-U2-Dev -DataRoot D:\AniMeidoDev\u2 -Version 2.3.0 -AsPending
& D:\AniMeido-U2-Dev\Start-Dev.cmd
# 切换为 2.3.0，previous 为 2.2.0；显示主窗口后新版本标记为健康
# 再次完整退出主程序

# 3. 加入立即退出的假版本：whoami.exe 改名为 AniMeido.App.exe，不会标记健康
.\Tools\New-DevInstall.ps1 -Root D:\AniMeido-U2-Dev -DataRoot D:\AniMeidoDev\u2 -Version 2.4.0 -AsPending -Broken
& D:\AniMeido-U2-Dev\Start-Dev.cmd  # 第一次：切换到假版本，failedStarts=1
# 等待假版本退出后再执行，不能连点
& D:\AniMeido-U2-Dev\Start-Dev.cmd  # 第二次：failedStarts=2
# 再等假版本退出
& D:\AniMeido-U2-Dev\Start-Dev.cmd  # 第三次：自动回到 2.3.0，主窗口显示一次回滚提示
```

预期：`failedVersions` 包含 `2.4.0`；回滚提示读取后 `rolledBackFrom` 清空；
健康后清理多余 `app-*`、`*.staging` 与旧更新包，保留 current、previous 和已有 pending。
`-Broken` 不执行数据库迁移，所以验证的是**无迁移自动回滚**分支。
迁移后回滚应另用确实升级 schema 且无法显示主窗口的版本人工验收：选择“是”先另存 db/wal/shm，
再恢复迁移前备份；“否”保留新版本、重新给两次机会。回滚前数据保存在
`<DataRoot>\Roaming\Backups\update\AniMeido-rollback-from-*\`，不会被迁移备份滚动清理删除。

独立模式启动器日志为 `<DataRoot>\Roaming\logs\launcher.log`（超过 1 MB 后轮换为 `launcher.1.log`）。
`--wait-pid <PID>` 最长等待 30 秒，超时不切换；当前安装已有主程序运行时只按 current 多开，不计失败。
安装模式使用固定 AppUserModelID `AniMeido.Desktop`；U4 快捷方式必须设置相同值，
**切换版本后通知设置是否保留、通知激活路径、托盘和退出行为仍需人工验收**。

## C2b 合成库与独立数据验收

`ANIMEIDO_C2B_FIXTURE_DIRECTORY` 指定合成库生成位置。输出到一个新根的 `<根>\Roaming\`，即可通过 `ANIMEIDO_DATA_ROOT=<根>` 直接启动，不再需要 Windows 沙盒。
生成器拒绝覆盖已有目录；在第一次启动 App 前生成，不复制真实用户数据库。

```powershell
$previous = $env:ANIMEIDO_C2B_FIXTURE_DIRECTORY
try {
    $env:ANIMEIDO_C2B_FIXTURE_DIRECTORY = 'D:\AniMeidoDev\c2b\Roaming'
    dotnet test .\AniMeido.Tests --no-restore --filter FullyQualifiedName~GenerateSyntheticPendingReviewDatabase
} finally {
    $env:ANIMEIDO_C2B_FIXTURE_DIRECTORY = $previous
}
.\Tools\New-DevInstall.ps1 -Root D:\AniMeidoDev\install -DataRoot D:\AniMeidoDev\c2b -Version 2.1.2
& D:\AniMeidoDev\install\Start-Dev.cmd
```

确认主窗口标题和托盘提示包含“（独立数据：c2b）”，`Roaming\logs` 中有根目录明确的 Warning。
在“待确认记录”执行一次 C2b 操作，再确认真实 `%APPDATA%\AniMeido` 和 `%LOCALAPPDATA%\AniMeido` 的修改时间未变化。
以上是维护者人工验收步骤，不由脚本或测试自动启动 UI。

## Uno 桌面开发安装

`New-DevInstall.ps1` 和 `Publish-Release.ps1` 默认选择 `AniMeido.Desktop`。已有命令仍可带 `-Uno`。主程序仍叫 `AniMeido.App.exe`，可选插件使用独立的 Uno 宿主 `PluginHost/AniMeido.PluginHost.exe`。基础安装不内置 Player。

在仓库根目录生成一份独立开发安装：

```powershell
.\Tools\New-DevInstall.ps1 -Root D:\AniMeidoDev\uno-install -DataRoot D:\AniMeidoDev\uno-data -Version 3.0.0-uno.1 -Uno
& D:\AniMeidoDev\uno-install\Start-Dev.cmd
```

两个目录须为本次验收选定的新路径。脚本仅生成开发安装，启动由维护者执行。新外壳的全面页面验收、安装更新和回滚复验仍在进行。

`Publish-Release.ps1` 同样使用 Uno 外壳；正式发布由维护者手动触发 CI；安装验收独立进行。

## U3 应用内更新人工验收（本地签名源）

以下全部由维护者手动执行。构建、单元测试不代表 WinUI、托盘退出或版本切换已验收。
沿用 U2：使用独立安装根和 `-DataRoot`，通过 `Start-Dev.cmd` 启动。脚本不会启动应用；未指定数据根时仍遵循当前环境变量。

### 测试密钥与编译开关

只有 `-p:AniMeidoUpdateTestSource=true` 定义 `UPDATE_TEST_SOURCE`，才编入测试公钥和本地映射处理器。
`New-DevInstall.ps1 -UpdateTestSource` 将属性传给 Updates 构建与 App 发布；正式发布不设此属性。
单独设置环境变量不能启用映射。普通安装只接受内置生产公钥签名的清单，不接受本地测试签名。

当前条件编译公钥配套私钥经维护者批准新生成，位于仓库外：
`D:\AniMeidoDev\u4\keys\update-test.pem`（U4 验收沿用同一把）；同目录的 `update-test-public.txt` 是单行 SPKI Base64 公钥。
**私钥不进仓库、不放 CI、不复制到更新源目录，不输出其内容。**
换机器或遗失私钥时，在新的仓库外路径用签名工具生成密钥，再将公钥文件的单行内容填入
`AniMeido.Updates/UpdateTrustedKeys.cs` 的 `#if UPDATE_TEST_SOURCE` 分支，并重建测试安装：

```powershell
$keys = 'D:\AniMeidoDev\u4\keys'
$cache = Join-Path $env:USERPROFILE '.nuget\packages'
# 仅在需要新密钥时执行；已有目标文件会拒绝覆盖。
New-Item -ItemType Directory -Path $keys -Force | Out-Null
dotnet run --project .\Tools\AniMeido.UpdateSigner "-p:RestoreSources=$cache" -p:NuGetAudit=false -- keygen --private "$keys\new-update-test.pem" --public "$keys\new-update-test-public.txt"
```

### 准备安装、两个通道的包与签名清单

在仓库根目录使用 PowerShell 7。下面使用当前配套的 `update-test.pem`，不能用不匹配的私钥。
安装根必须为空或尚不存在。ZIP 必须包含完整程序和 PluginHost，根级有 `AniMeido.App.exe`，不能再套一层目录。

```powershell
$acceptance = 'D:\AniMeido-U3-Acceptance'
$install = Join-Path $acceptance 'install'
$source = Join-Path $acceptance 'source'
$cache = Join-Path $env:USERPROFILE '.nuget\packages'
$private = 'D:\AniMeidoDev\u4\keys\update-test.pem'
$public = 'D:\AniMeidoDev\u4\keys\update-test-public.txt'
.\Tools\New-DevInstall.ps1 -Root $install -DataRoot (Join-Path $acceptance 'data') -Version 2.2.0 -UpdateTestSource

foreach ($release in @(
    @{ Channel = 'stable'; Version = '2.3.0' },
    @{ Channel = 'preview'; Version = '2.4.0-preview.1' }
)) {
    $channel = $release.Channel
    $version = $release.Version
    $payload = Join-Path $acceptance "payload-$version"
    $channelRoot = Join-Path $source "win-x64\$channel"
    New-Item -ItemType Directory -Path $channelRoot -Force | Out-Null
    dotnet publish .\AniMeido.Desktop -c Release -r win-x64 -p:PublishProfile=win-x64 "-p:AniMeidoVersion=$version" -p:AniMeidoUpdateTestSource=true "-p:RestoreSources=$cache" -p:NuGetAudit=false --output $payload
    if ($LASTEXITCODE -ne 0) { throw "发布 $version 失败" }
    $name = "AniMeido-$version-win-x64.zip"
    $zip = Join-Path $channelRoot $name
    Compress-Archive -Path (Join-Path $payload '*') -DestinationPath $zip
    $manifest = Join-Path $channelRoot 'release.json'
    dotnet run --project .\Tools\AniMeido.UpdateSigner --no-restore -- manifest --zip $zip --version $version --channel $channel --url "https://dl.animeido.com/updates/win-x64/$channel/$name" --release-date 2026-10-04 --min-updatable-from 2.2.0 --out $manifest
    if ($LASTEXITCODE -ne 0) { throw "生成 $channel 清单失败" }
    dotnet run --project .\Tools\AniMeido.UpdateSigner --no-restore -- sign --private $private --file $manifest
    if ($LASTEXITCODE -ne 0) { throw "签名 $channel 清单失败" }
    dotnet run --project .\Tools\AniMeido.UpdateSigner --no-restore -- verify --public $public --file $manifest --channel $channel
    if ($LASTEXITCODE -ne 0) { throw "验签 $channel 清单失败" }
}
$env:ANIMEIDO_UPDATE_TEST_ROOT = $source
& (Join-Path $install 'AniMeido.exe')
```

映射根对应 URL 的 `/updates/`，所以两个目录是 `source/win-x64/stable/` 和 `source/win-x64/preview/`，
各包含 ZIP、release.json 和 release.json.sig。其他 URL 原样放行，请勿在本地验收清单填其他域名。
本地映射支持 Range；验签、包大小/哈希和解压仍走正式代码。可加 `--notes-file <UTF-8 文本>` 测试说明。
生成包/清单与签名工具仅操作本地文件；重新签名已存在文件须明确加 `--overwrite`。

### 七项主流程验收（对应 U3 方案 §7）

1. **stable**：2.2.0 启动提示 2.3.0；下载中取消一次，确认 `packages/<sha256>.zip.partial` 保留，
   再重试续传。可用较大的完整包便于点击取消；准备完成后 ZIP 已删除。
2. 选择“立即重启”：启动器等旧 PID 退出，切到 2.3.0；数据库初始化完成且主窗口显示后，
   currentHealthy 为 true，保留 current/previous，清理多余版本和已完成 ZIP。
   `.partial` 最后修改时间在 14 天内保留，早于 14 天才删除。
3. **preview**：设置页切到预览版立即检查到 2.4.0-preview.1；下载后选“下次启动时更新”，
   current 不变、pending 已设置。完整退出，再从 AniMeido.exe 启动，应切到预览版。
4. **切回 stable**：显示已是最新，不降级；切换通道不会撤销已经准备好的 pending。
5. **篡改清单**：在没有 pending 时改 release.json 一个字节、不重签。手动检查显示签名失败，
   提示不出现清单中的版本、说明或包地址；启动检查只记 Warning。之后还原原始字节或重签。
6. **非安装模式**：直接运行不在 `app-<版本> + state.json` 结构里的 AniMeido.App.exe，
   仍读 version.json 并通过浏览器下载；设置页不显示通道，显示旧安装方式说明。
7. **托盘常驻**：开启常驻后选择立即重启，主程序与 PluginHost 均完整退出，不只是隐藏窗口；
   新版本正常启动。启动器缺失/创建失败时提示错误，不退出主程序，pending 保留。
   `--wait-pid` 超过 30 秒由启动器提示手动关闭、不切换，下次启动仍可切换。

### 补充分支与回滚前数据

- 跳过 stable/preview 指定版本：启动不提示；手动仍提示，下载或稍后再说取消跳过。
- failedVersions 中的版本：启动不提示，手动检查警告“曾启动失败并回滚”，仍允许重试。
- 低于 minUpdatableFrom：提示官网重新安装，不能应用内安装。
- 下载、权限、磁盘和校验失败：对话框内显示原因/路径、重试与关闭，不残留后台下载。
  同名 app-* 已存在但不是 pending 时拒绝且不删除；SetPending 失败不改 current。
- U2 迁移后回滚产生 `Backups/update/AniMeido-rollback-from-*` 时，安装模式设置页显示来源版本/时间；
  打开文件夹仅查看所选目录；删除前确认，不能删除当前数据库、更新前备份或其他目录。
  没有数据时隐藏；**不做恢复功能**，恢复入口留到首次结构升级前的独立批次。
- 普通构建不设 AniMeidoUpdateTestSource：PublicKeys 只含生产公钥、App 无 UpdateTestSourceHandler 类型，
  且没有 ANIMEIDO_UPDATE_TEST_ROOT 映射代码；切勿将开发测试构建用于正式分发。

## 插件目录分发

每个通道分别维护 `plugins/stable/catalog.json`、`plugins/preview/catalog.json` 和同名 `.sig`。
首发不单独发布空目录。首个 stable 候选只包含 Bangumi 0.3.0，最低主程序版本为 3.0.1。不放入播放器、实验插件或验收样例。

维护者交付顺序：先完成 Windows 3.0.1 的升级与回退验收；使用与目录记录相符的插件包（不要临时重打），离线签名并核验目录，再按下述顺序上传。

条目包含 `id`、`name`、`description`、`version`、`minAppVersion`、可选的 `maxAppVersion`，
以及 `package`（`urls` 为 HTTPS 地址数组、`size` 为字节数、`sha256` 为包的 SHA-256）。
目录里的插件 ID 和版本必须与包内清单相同。每个版本使用不同的包 URL。
维护者使用现有离线签名流程，不把私钥交给客户端。以 stable 为例：

```powershell
dotnet run --project Tools/AniMeido.UpdateSigner -- sign --private $privateKey --file $catalog
dotnet run --project Tools/AniMeido.UpdateSigner -- verify-catalog --public $publicKey --file $catalog --channel stable
```

先上传包，再发布相应通道的目录和签名。两者暂不同步时客户端会拒绝目录，不会安装。
发布后通过设置 → 插件 → 浏览在线插件目录检查。桌面主程序发布工作流不代发插件目录。

## U4 完整安装包与本地发布（Publish-Release.ps1）

3.0.0 起使用 Uno 桌面版。脚本只生成产物，不安装、不启动、不上传。Windows CI 通过
`-PrepareForSigning` 生成待签名的清单和安装包，签名在独立的 Linux 任务完成。本地仍可显式传入 `-PrivateKey` 离线签名。

### 生产密钥：离线生成与保管（仅由维护者执行）

本批已经填入维护者提供的 2026-10-04 生产公钥；**不要为本次验收再次生成不同密钥**。
请先确认配套私钥仍在离线介质中、且已有两份独立备份。下面是将来首次准备或换钥的操作步骤，
不是让 AI 执行，也不是让 AI 查看私钥：

1. 在离线 Windows 环境预先准备 .NET SDK、签名工具与已有构建依赖。离线构建签名工具：

   ```powershell
   dotnet build .\Tools\AniMeido.UpdateSigner -c Release --no-restore
   ```

2. 将两个空的目标路径放在仓库外的离线介质中，用已构建的工具生成 ECDSA P-256 密钥。
   工具拒绝覆盖已有文件；不要把私钥路径指向仓库、CI 工作目录或云同步目录。

   ```powershell
   dotnet .\Tools\AniMeido.UpdateSigner\bin\x64\Release\net10.0\AniMeido.UpdateSigner.dll keygen --private E:\OfflineKeys\update.pem --public E:\OfflineKeys\update-public.txt
   ```

3. 只将公钥文件的单行 SPKI Base64 内容放到 `UpdateTrustedKeys.cs` 的 `#if UPDATE_TEST_SOURCE`
   之前，供普通与测试构建共同信任；保留测试公钥的条件编译分支。重新审查并提交公钥源码。
4. 私钥保留两份离线备份，放在两个不同的物理介质、分别保管。检查备份可读性由维护者自行完成。
   CI 仅在 GitHub 的 `release-signing` 环境配置 `UPDATE_SIGNING_PEM`，只允许 `main` 分支，不设置第二次人工审批。不要使用仓库级签名密钥；密钥不进源码、日志、构建附件或 R2。
5. 若私钥遗失或泄露，不能直接用新钥替代线上签名；需要内置新公钥的重装版本及相应公告。
   生产密钥轮换是独立发布决定，不由发布脚本自动完成。

### 生成一次发布产物

需要 PowerShell 7.6 或更高版本、.NET 10 SDK、Native AOT C++ 工具链和 Inno Setup 6。
可用 `-IsccPath` 指定 Inno 编译器。未指定时，先查找 PATH 中的 `ISCC.exe`，
再使用 `%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe`。
PATH 找不到 `vswhere.exe` 时，脚本会自动补上 `%ProgramFiles(x86)%\Microsoft Visual Studio\Installer`，
结束时恢复原 PATH；如果那里也没有该程序则停止。

先审查并提交本批修改、版本说明与生产公钥，确保工作区干净（含未跟踪文件）；
脚本拒绝覆盖已存在的 `artifacts\release\<版本>\`。失败时保留本次目录供检查，不自动清理或重试覆盖。
命令在仓库根目录执行；下面路径均是维护者自行选择的示例，不代表当前私钥位置：

```powershell
pwsh -File .\Tools\Publish-Release.ps1 -Version 3.0.0 -Channel stable -PrivateKey E:\OfflineKeys\update.pem -Notes .\release-notes.txt
pwsh -File .\Tools\Publish-Release.ps1 -Version 3.1.0-preview.1 -Channel preview -PrivateKey E:\OfflineKeys\update.pem -Notes .\release-notes.txt -IsccPath 'D:\Inno Setup 6\ISCC.exe'
```

`-Notes` 可省略，使用简短的版本说明；自定义说明不能空白或超过 16000 字符。
stable 3.0.0 会强制加入安装位置迁移、应用内更新、旧版卸载、数据保留与 2.x 不再支持的说明。
`-MinUpdatableFrom` 默认 `3.0.0`。stable 不能带预发布后缀，preview 必须带；构建元数据不参与
更新版本比较，stable 的旧客户端 `latestVersion` 去掉构建元数据、仅保留三段数字。

步骤：检查 SemVer/通道/干净工作区 → 发布 App（含 PluginHost）→ AOT 发布启动器 → 完整 ZIP
→ 生成清单/离线签名/用内置生产公钥验签 → 生成初始安装镜像与 Inno 安装包 → stable 的
`version.json` → 检查生产公钥存在、测试公钥/本地映射不存在 → 打印附件清单和 SHA-256。
普通构建显式设 `AniMeidoUpdateTestSource=false`，不会启用测试源。

输出在 `artifacts\release\<版本>\`：

- `AniMeido_setup_<版本>.exe`：完整按用户安装包；快捷方式和完成页运行固定启动器。
- `AniMeido-<版本>-win-x64.zip`：根级直接是 App 文件（包含 PluginHost），不包含启动器或安装状态。
- `release.json` 与 `release.json.sig`：更新清单及离线签名。
- `version.json`（仅 stable）：旧客户端清单，字段为 latestVersion、downloadUrl、releaseNotes、minAppVersion；
  minAppVersion 固定 `1.0.0`，latestVersion 仅三段数字，releaseNotes 非空。
- `install\`：仅启动器、`app-<版本>\` 与初始 `state.json`；previous/pending 为空，currentHealthy 为 false。
  `launcher\` 和 `release-notes.txt` 是本地中间产物，**不是 Release 附件**。

只编译已有镜像时，安装脚本不含本机绝对路径，三个参数均由编译命令传入：

```powershell
& 'D:\Inno Setup 6\ISCC.exe' '/DAppVersion=3.0.0' '/DInstallImage=D:\U4-SandboxPayload\install' '/DOutputDirectory=D:\U4-SandboxPayload' .\Installer\AniMeido.iss
```

### 在 Actions 触发发布

1. 将发布提交推送到 `main`。版本取自 `Directory.Build.props`；提交必须包含对应的 `docs-public/release-notes-<版本>.md`。确认该提交的 push CI 通过。
2. 打开 **Actions → Release to R2 → Run workflow**，选择 `main`。也可执行 `gh workflow run release-to-r2.yml --ref main`。无需先建 tag 或 GitHub Release。
3. Windows 构建安装包和更新 ZIP。签名任务只签本次构建的 `release.json`，使用 `release-signing` 环境的 `UPDATE_SIGNING_PEM`。上传任务重新验签、核对 ZIP 并检查 R2 通道版本。测试、公钥校验或版本检查失败时不会切换更新通道。
4. CI 将安装包传到 R2 根目录，ZIP 传到 `updates/win-x64/<stable 或 preview>/`；最后传签名，再传清单。稳定版和预览版使用不同通道。签名覆盖更新清单，不是 Windows 安装包的 Authenticode 签名。
5. 如果上传中断，在同一次运行点 **Re-run failed jobs**，复用原产物；不要重新构建同一版本替换线上包。Actions 附件保留 14 天。稳定版上传后，CI 从公网完整下载本次安装包，与本次构建逐字节比对，并确认公网 stable 清单已经切到本版。成功后只更新官网仓库 `XAN9xXx/animeido.com` 的 `main:version.json`，沿用该次构建的更新说明。下载、核对或推送失败时不会强推；重跑不会降级或产生空提交。预览版跳过整个官网任务。

官网使用独立的 `website-release` 环境（只允许 `main`），其中 `WEBSITE_DEPLOY_KEY` 对应官网仓库的可写部署密钥。官网任务不使用产品签名私钥或 R2 写入凭据。

一次性配置：签名环境仅允许分支 `main`。R2 上传使用 `R2_ACCOUNT_ID`、`R2_BUCKET_NAME`、`R2_ACCESS_KEY_ID`、`R2_SECRET_ACCESS_KEY`，权限限于目标桶。下面的命令只在初始化或轮换环境密钥时使用，私钥通过标准输入传递：

```powershell
Get-Content -Raw -LiteralPath '<离线 PEM 路径>' | gh secret set UPDATE_SIGNING_PEM --env release-signing
```

沙盒重点验收：无 UAC 的新安装与启动健康标记、同版本覆盖/更高版本覆盖/降级拒绝、
卸载默认保留数据与显式删除数据、旧版托盘仍运行时阻止安装且可重试、旧卸载 UAC 取消后新安装仍可用、
下次启动的可关闭迁移 InfoBar、更新后 Windows“已安装的应用”里的 DisplayVersion。
旧版若登记在 HKCU，还要检查卸载后新快捷方式仍存在且指向启动器；安装器会在 Inno 临时目录中
暂存并恢复新快捷方式，避免旧卸载日志删除同名的当前用户链接，同时保留 AppUserModelID。
主窗口“卸载旧版本”按钮也会将现有链接暂存在内存中，只恢复被旧卸载程序删掉的链接，不覆盖仍存在的链接。
通知设置、托盘、快捷键、PluginHost 完整退出和 Defender 更新耗时仍需按 U4 方案 D9 人工验收。
