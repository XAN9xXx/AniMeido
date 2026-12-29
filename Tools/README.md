# Tools：插件打包与发布辅助脚本

用 **PowerShell 7（`pwsh`）或更高版本**运行本目录下的脚本。Windows 自带的 PowerShell 5.1 缺少所需的 .NET API，脚本会在启动时检查版本。

`New-DevInstall.ps1` 和 `Publish-Release.ps1` 会在 PowerShell 进程内加载 net10.0 的更新核心，
因此需要 **PowerShell 7.6 或更高版本（基于 .NET 10）**；仅安装 .NET 10 SDK 不会升级旧版 PowerShell 的运行时。

| 脚本 | 作用 | 由谁调用 |
| --- | --- | --- |
| `pack-plugin.ps1` | 把插件构建输出打成 `.animeido-plugin` 包（ZIP，内含带 SHA-256 的 `plugin.json` 清单） | 执行 Player / AI / Bangumi 项目的 `PackPlugin` 构建目标时调用，也可手动调用 |
| `prepare-libmpv.ps1` | 下载并校验固定版本的 libmpv，放到 Player 插件的 `runtimes\win-x64\native\` | 维护者手动执行；打包 Player 前执行一次即可 |
| `pack-player-source.ps1` | 把一个播放源目录打成 `.animeido-source` 包 | 手动调用 |

## 用本机 metadata 验收作品详情

1. 启动查询服务，让它只监听本机回环地址。
2. 在 PowerShell 里把 `ANIMEIDO_DATA_ROOT` 设为新目录的绝对路径，避免读到旧版详情缓存。将 `ANIMEIDO_LOCAL_METADATA_PORT` 设为查询服务的端口。
3. 在同一窗口启动桌面端。只有独立数据目录使用这个端口，图片仍从线上图片服务获取。

## 本机反馈收件箱

在仓库根目录运行下面的命令。接收端只用 Python 3 标准库，只监听本机；SQLite 文件请放在独立目录，避开个人追番数据库和仓库。按 Ctrl+C 停止。

```powershell
python -B Tools/feedback/receiver.py --db <inbox-dir>/inbox.sqlite
```

用独立数据根启动桌面端，在「设置 → 问题与建议」提交。每分钟最多收五条新反馈，原样重试返回原编号。没有附件下载接口。可用 SQLite 查询收件情况，无需展开正文或附件：

```sql
SELECT receipt, datetime(created, 'unixepoch', 'localtime') AS received,
       json_extract(payload, '$.category') AS category,
       json_array_length(payload, '$.attachments') AS files
FROM feedback ORDER BY created DESC;
```

运行接收端测试：`python -B -m unittest discover -s Tools/feedback`。将 `ANIMEIDO_TEST_FEEDBACK_PORT` 设为**独立测试收件箱**的端口，再运行 `dotnet test AniMeido.Desktop.Tests --filter FullyQualifiedName~DesktopFeedbackSubmissionTests`，可让 Uno 表单测试向该收件箱提交两条测试反馈。

## Android 正式发布

在 `AniMeido.Mobile/AniMeido.Mobile.csproj` 中同时递增 `ApplicationDisplayVersion`（如 `0.1.1`）和 `ApplicationVersion`（如 `2`）。等 `main` 上对应提交的 push CI 通过，再在 GitHub Actions 手动运行 [Release Android to R2](../.github/workflows/release-android-to-r2.yml)，分支选 `main`。普通推送不发包。两端发布共用队列，避免同时写官网。

只有当前提交相对父提交**仅修改这份 Android 发布工作流**，且当前提交没有成功的 push CI 记录时，工作流才会检查父提交在 `main` 上的 push CI 是否通过。修改应用、依赖或其他文件时不能复用。

1. **构建**：用 .NET 10、JDK 21、Android SDK Build Tools 36.0.0 生成正式包名的 Release APK，先对齐。工具从 APK 读取实际版本和版本号，对照官网 `android.json`，两项都必须比上一版大。首次发布时官网版本和链接为空。
2. **签名**：独立任务只下载本次构建的对齐包。`android-signing` 环境只允许 `main`，配置 `ANDROID_KEYSTORE_BASE64`（PKCS#12 文件的 Base64）和 `ANDROID_KEYSTORE_PASSWORD`。别名为 `animeido-android`，密钥和密钥库使用同一密码。仅签名步骤接触这两项凭据，后续检查 APK 签名与 16 KB 对齐。
3. **上传**：沿用 Windows 的 R2 配置，在桶根目录创建 `AniMeido-<版本>-android.apk`。同名对象不会被覆盖。
4. **官网交接**：`website-release` 任务重新核对网站仓库中的版本，检查签名，下载公开 APK 与签名产物逐字节比较。一致后只提交 `android.json`。Windows 的 `version.json` 独立更新。

如果上传后官网任务失败，在原运行中重跑失败的任务，复用同一份签名产物。若同名对象与签名产物不同，先查清原因，再递增两个版本号重新发布。

## Android 官网 APK：本地准备

在仓库根目录用 JDK 21、Android SDK 36 和 .NET 10 Android 工作负载打包。正式版使用独立包名。即使已经还原 Debug 依赖，也要为 Release 重新还原。

```powershell
dotnet build AniMeido.Mobile/AniMeido.Mobile.csproj -c Release -t:Package `
  -p:BuildingInsideVisualStudio=true -p:BuildProjectReferences=true `
  -p:ApplicationId=com.animeido.mobile `
  "-p:AndroidSdkDirectory=$env:ANDROID_HOME" "-p:JavaSdkDirectory=$env:JAVA_HOME"
```

SDK 的 `Package` 目标生成未签名的 `AniMeido.Mobile/bin/Release/net10.0-android/com.animeido.mobile.apk`，跳过默认的调试签名。未签名包、隔离验收包和调试签名包都禁止上传官网。

#### 签名和覆盖安装

0.1.1（版本号 2）是首个使用正式发布密钥的版本。后续版本沿用这把密钥。手动签名时，把 `$out` 设为仓库外的输出目录，`$keystore` 和 `$keyAlias` 指向正式密钥库和别名。密码在提示时输入。

```powershell
$env:PATH = "$env:JAVA_HOME\bin;$env:ANDROID_HOME\build-tools\36.0.0;$env:ANDROID_HOME\platform-tools;$env:PATH"
$raw = 'AniMeido.Mobile/bin/Release/net10.0-android/com.animeido.mobile.apk'
$aligned = Join-Path $out 'AniMeido-0.1.1-android-unsigned-aligned.apk'
$apk = Join-Path $out 'AniMeido-0.1.1-android.apk'
zipalign -P 16 4 $raw $aligned
zipalign -c -P 16 4 $aligned
apksigner sign --ks $keystore --ks-key-alias $keyAlias --out $apk $aligned
apksigner verify --verbose $apk
```

已有对齐包就从 `zipalign -c` 开始。每步成功后再继续。先[对齐](https://developer.android.com/tools/zipalign)，再[签名](https://developer.android.com/tools/apksigner)，签名后不再改包。

1. 首次发布用独立测试设备全新安装。若有旧测试包，先导出完整档案，不要直接卸载。签名不同的同包名 APK 无法覆盖安装。后续版本在上一正式版中留下书架、半分评分、笔记、图片和补番计划，再用 `adb install -r $apk` 覆盖安装，核对记录。
2. 旧版 USB 配对只用于本地联调。切到公网后应显示未配对。让手机用移动网络、电脑用另一张网，在手机「我的番剧 → 设备同步」和电脑「设置 → 数据管理 → 配对与同步」用 6 位码重新连接。
3. 配对后先核对两端书架没有自动变化。手机确认上传，电脑预览后确认；再由电脑改评分，手机确认。两边分别把同一评分改成不同值，先让一端提交，再在另一端选择要保留的分数。检查笔记、图片和计划仍各自留在本机。最后撤销测试设备、断开最后一台，清理测试空间。

#### 官网下载入口

工作流会自动交接。手动交接时，以 0.1.1 为例，先将正式签名包上传到 `https://dl.animeido.com/AniMeido-0.1.1-android.apk`，再在主仓库根目录运行：

```powershell
python -B Tools/website_version.py promote-android 0.1.1 $apk <website-repo>\android.json
```

脚本检查正式包名、版本、版本号、调试标记和签名，核对公网内容后只更新本地官网仓库的 `android.json`。手动交接时需另行推送。上线后检查中英文首页的按钮和实际下载。

## 双端个人同步：本地联调

在仓库根目录运行。服务只监听 127.0.0.1，脚本自建临时服务库和两份临时个人库，不需要手机或真实凭证。

```powershell
dotnet restore AniMeido.Plugin.Base.Core.Tests
dotnet build Tools/PersonalSync
python -B Tools/PersonalSync/test_local.py (Resolve-Path Tools/PersonalSync/bin/x64/Debug/net10.0/PersonalSync.dll)
```

脚本检查单次配对、半分评分、取消标记、冲突选择、旧预览、服务重启和断开，也检查协议 2 的偏好校验，以及旧客户端更新或清空标记后服务端是否保留偏好。

**两个客户端默认走公网 HTTPS。** 手动连接本地服务时按平台设置：

- Windows：使用独立数据目录，设置 `ANIMEIDO_SYNC_LOOPBACK=1`。
- Android：构建独立 Debug 包（`com.animeido.mobile.debug` 或 `com.animeido.mobile.recovery.review`）时传入 `-p:AniMeidoSyncLoopback=true`，再执行 `adb reverse tcp:18768 tcp:18768`。

本地测试凭证和上次同步记录留在原目录。切换到公网后需要重新配对。

### 公网同步后端

**偏好同步（开发版）：先升级服务端，再分发客户端。** 公网路径仍用 `/personal-sync/v1/`。新版客户端预览时请求 `GET state?protocol=2`，响应未声明协议 2 就停止预览，不会退回仅同步标记和评分。新版服务端仍接受旧客户端的读写，旧端不会覆盖偏好。升级后用隔离数据验证新旧端交替写入；下面的无凭证检查只能确认入口响应，不能证明协议兼容。

公网入口为 `https://api.animeido.com:38443/personal-sync/v1/`。同步和资料服务共用 nginx 与 TLS 证书。nginx 将同步请求转发到本机 `127.0.0.1:18768`，数据写入独立数据库。手机端从「我的番剧 → 设备同步」进入，Windows 从「设置 → 数据管理 → 配对与同步」进入。

- 程序：`dotnet publish Tools/PersonalSync -c Release -r linux-x64 --self-contained true`；安装到 `/opt/animeido-personal-sync/releases/<版本>`，用 `current` 指向该目录。Windows 上传的程序文件要恢复 Linux 权限：目录 0755、普通文件 0644、入口程序 0755，均由 root 拥有；不要直接使用归档内的权限。
- 服务：[systemd 单元](PersonalSync/animeido-personal-sync.service) 安装为 `animeido-personal-sync.service`。SQLite 位于 `/var/lib/animeido-personal-sync/sync.sqlite`；目录 0700，禁止对外提供文件。同步只保留当前状态，历史版本需要另行备份。
- nginx：[限流配置](PersonalSync/deploy/nginx-limits.conf) 放在 `/etc/nginx/conf.d/personal-sync-limits.conf`；[路径配置](PersonalSync/deploy/nginx-location.conf) 放在 `/etc/nginx/snippets/animeido-api.d/personal-sync.conf`。更新或重新下发 metadata 的 nginx 模板时，**在 `api.animeido.com` 的 TLS server 内保留 `include /etc/nginx/snippets/animeido-api.d/*.conf;`**，不加到 img 站点。先 `nginx -t`，再 reload。
- 无凭证检查：对公网前缀下的 `state` 发 GET，应返回 `401` 和 `Cache-Control: no-store`；`404` 优先检查 nginx include，`502` 检查回环服务。当前限制为每空间 16 台设备、服务最多 1024 个空间；6 位配对码单次可用，5 分钟失效，服务全局最多同时保留 8 个活跃码，配对校验另有限流。最后一台设备主动断开后删除服务上的空间。
- 数据范围：「确认同步」和「确认一致」都提交合并后的完整状态。Windows 3.0.1 和 Android 0.1.1 只传标记和评分；协议 2 另传看完习惯、评分分界、作品整体态度和是否参与口味推断，不传推断结果。见[数据与隐私](../docs-public/data-and-privacy.md#设备同步)。
- 数据限制：标记和评分合计最多 10,000 部，协议 2 的作品偏好另限 10,000 部，**整份请求共用 1 MiB 上限**。作品 ID 必须为正数。未匹配的旧作品留在本机，预览显示跳过数量。重新匹配后再预览即可参与同步。
- 公网联调测试只在明确需要时运行：在一个新的 PowerShell 进程设置 `ANIMEIDO_TEST_PUBLIC_SYNC=1`，运行 `dotnet test AniMeido.Plugin.Base.Core.Tests --filter FullyQualifiedName~PublicDeviceSyncTests`。它会在公网创建临时空间、确认测试用的标记和评分、撤销设备并断开清理，默认测试不会触网。

## 独立桌面窗口性能验收

保持窗口大小、缩放、字体和数据不变。每次采一个场景：设置页静置、连续滚动或切换筛选、回设置页静置。静置对照使用相同时长。

```powershell
Get-Process AniMeido.App | Select-Object Id, MainWindowTitle
.\Tools\Measure-DesktopAcceptance.ps1 -ProcessId (Read-Host '独立窗口的进程 ID') -Seconds 30 | Format-List
```

需要帧数据时追加 `-PresentMonPath <PresentMon 命令行程序的绝对路径>`。工具只读指定进程，只输出到终端。内存分为专用工作集与专用提交量。CPU 的 100% 对应一个逻辑核。帧间隔按交换链分别统计；最长间隔对应的 CPU 是同一采样时段的均值。静置时应用可能不提交画面。

## 打包 Player 插件

在线播放器已停用，主程序拒绝安装旧播放器包。以下命令供维护 Player 源码时使用。当前版本不分发 Player，发布验收也不涉及实际播放。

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

先准备好插件目录，再从仓库根目录直接打包。下面沿用旧版 Player 的示例参数；执行前按所用清单填写版本号、最低 App 版本和输出文件名，否则脚本会拒绝打包。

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

脚本使用 Microsoft.NET.Test.Sdk 的 Code Coverage 采集器和根目录的 `coverage.runsettings`，分别运行核心、插件协议、更新、Bangumi 和 Windows 测试（`--no-restore`）。加 `-IncludeDesktop` 可同时采集耗时较长的 Uno 离屏桌面测试。只采集测试进程加载的程序集。例如 PluginHost 的握手、上下文及进度队列测试能计入覆盖率，另起进程运行的插件不会计入。

Bangumi 与 Core 测试项目用链接文件编译部分产品源码。报告里的 `AniMeido.Plugin.Bangumi.Tests` 和 `AniMeido.Plugin.Base.Core.Tests` 分别包含账号插件和手机端的这部分源码，已排除测试目录及 `TestSupport`，不能代表完整插件或 Android 应用。中转服务单列为 `AniMeido.BangumiRelay`。

每个项目单独生成 Cobertura 报告，保存在 Git 忽略的 `TestResults/coverage/<时间戳-GUID>/<测试项目>/`。终端列出各程序集的行覆盖率和分支覆盖率。`not collected` 表示缺少采样数据。测试、采集或生成报告失败时，脚本返回非零退出码。

脚本还会用 Git 列出已跟踪的 C# 文件，按源码目录汇总本轮报告。只计入采集器实际报告的非测试源码行；同一文件、同一行在不同类或项目中只计一次，任一处命中就算覆盖。这样不会把 Uno 的临时生成代码计入分母。表中 `Tracked` 是已跟踪的非测试 C# 文件数，`Reported` 是其中有行数据的文件数。没有行数据的文件（例如未加载的程序集、只有声明的文件）不计入行覆盖率分母，整行没有数据时显示 `n/a`，不当成 0%。因此不能把结果当成全仓覆盖率；分支覆盖率仍按原始报告查看。修改汇总规则后可单独运行 `pwsh -File .\Tools\coverage\SourceCoverage.Tests.ps1`，无需构建。

## 安装与安全说明

在「应用设置」中安装受支持的可选插件包；安装或更新后，在设置中重新加载可选插件宿主即可生效，不需要重启主程序。已停用的 Player 不适用。

插件和主程序拥有相同的本地权限。安装本地包前，请先确认来源可信。插件包没有发布者签名，包内清单中的哈希用于检查文件与清单是否一致。通过在线目录安装时，主程序还会验证目录签名，并按目录核对下载包的大小和哈希。

## 应用更新清单与离线签名（AniMeido.UpdateSigner）

签名工具全程离线，只读写本地文件。生产私钥保留离线备份；发布工作流的签名任务使用受限环境密钥。工具用 ECDSA P-256 / SHA-256 对 `release.json` 的原始字节签名，输出固定 64 字节的 P1363 签名。即使只改空格或换行，也必须重新签名。

在仓库根目录执行，先将示例版本和下载地址换成目标版本的值：

```powershell
# 生成 PKCS#8 PEM 私钥与单行 SPKI Base64 公钥；任一目标已存在就拒绝
dotnet run --project .\Tools\AniMeido.UpdateSigner -- keygen --private <offline-keys>\update.pem --public .\update-public.txt

# 根据完整 ZIP 生成清单；可重复 --url 添加镜像
dotnet run --project .\Tools\AniMeido.UpdateSigner -- manifest --zip .\AniMeido-2.3.0-win-x64.zip --version 2.3.0 --channel stable --url https://dl.animeido.com/updates/win-x64/stable/AniMeido-2.3.0-win-x64.zip --release-date 2026-11-01 --min-updatable-from 2.2.0 --notes-file .\release-notes.txt --out .\release.json

# 输出 release.json.sig；默认拒绝覆盖，重新签名时须明确加 --overwrite
dotnet run --project .\Tools\AniMeido.UpdateSigner -- sign --private <offline-keys>\update.pem --file .\release.json

# 验签后再校验 JSON，输出版本与通道；--public 也可直接传 SPKI Base64
dotnet run --project .\Tools\AniMeido.UpdateSigner -- verify --public .\update-public.txt --file .\release.json --channel stable
```

省略 --min-updatable-from 时使用 0.0.0，省略 --notes-file 时说明为空；
verify 省略 --channel 时按 stable 校验，预览版必须传 --channel preview。
manifest 的输出文件也拒绝覆盖。退出码：0 成功、1 校验/签名/文件操作失败、2 参数错误。
生产公钥由维护者于 2026-10-04 生成并提供，内置于 `AniMeido.Updates/UpdateTrustedKeys.cs` 的
`#if UPDATE_TEST_SOURCE` 之前，因此所有构建都包含它。生产私钥的使用范围见下方发布顺序。
普通构建只含生产公钥；测试源构建另加本地测试公钥，绝不能正式分发。

## 开发安装与版本回滚（New-DevInstall.ps1）

`New-DevInstall.ps1` 直接生成用于手动验收的安装目录，跳过 Inno 安装、快捷方式和卸载登记。安装根下的 Native AOT 启动器 `AniMeido.exe` 用同目录的 `e_sqlite3.dll` 读取恢复数据的 SQLite 版本。

先安装 Native AOT 所需的 C++ 工具链，在本机 NuGet 缓存中备好 App 和 win-x64 Native AOT 发布依赖。脚本只从缓存还原，缺少依赖时会停止并保留原有的 `state.json`。
若启动器发布报 `'vswhere.exe' 不是内部或外部命令`（部分 Visual Studio 环境脚本按 PATH 查找 vswhere），先执行 `$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;" + $env:PATH` 再运行脚本。

**请用独立的 Windows 测试账号或虚拟机验收启动器、安装和更新。** 当前开发版设置 `ANIMEIDO_DATA_ROOT` 后跳过 Windows 通知身份设置和通知注册，不能用该实例验收系统提醒投递。安装登记仍由同一 Windows 用户共享：主程序向启动器报告健康后，可能改写该用户已有的正式版卸载项 `DisplayVersion`。开始前，退出使用同一开发安装的 AniMeido 和 PluginHost。

- `-Root`：为新安装选择空目录，避开 Program Files、`%LOCALAPPDATA%\Programs\AniMeido` 和真实用户数据目录。为已有安装添加版本时必须加 `-AsPending`，由启动器切换。脚本拒绝覆盖已有版本目录。发布失败会保留暂存目录，供维护者检查后清理。
- `-DataRoot`（必填）：指定普通目录的绝对路径，避开真实的 Roaming、Local 数据目录和 `%LOCALAPPDATA%\Programs\AniMeido`。路径中不能含目录联接或符号链接。无效路径会让程序报错退出。
- **用 `Start-Dev.cmd` 启动。** 直接双击启动器会跳过脚本设置；未设置环境变量时会使用真实用户数据目录。启动器、主程序、PluginHost 和内置插件都使用数据根下的 `Roaming`、`Local` 和 `Pictures`。桌面偏好随数据根保存在 `desktop-settings.json`，独立模式跳过旧注册表偏好的导入。

在仓库根目录打开 PowerShell 7.6 或更高版本，将示例版本号换成递增的合法 SemVer：

```powershell
# 1. 建立第一版，App 按现有 win-x64 profile 自包含发布（包含 PluginHost）
.\Tools\New-DevInstall.ps1 -Root <install-dir> -DataRoot <data-dir> -Version 2.2.0
& <install-dir>\Start-Dev.cmd
# 数据库完成初始化且主窗口 Activate 后，state.json 的 currentHealthy 应为 true
# 如果主程序驻留托盘，从托盘菜单选择“退出”

# 2. 加入新版本；此时只设 pending，current 仍为 2.2.0
.\Tools\New-DevInstall.ps1 -Root <install-dir> -DataRoot <data-dir> -Version 2.3.0 -AsPending
& <install-dir>\Start-Dev.cmd
# 切换为 2.3.0，previous 为 2.2.0；显示主窗口后新版本标记为健康
# 再次完整退出主程序

# 3. 加入立即退出的假版本：whoami.exe 改名为 AniMeido.App.exe，不会标记健康
.\Tools\New-DevInstall.ps1 -Root <install-dir> -DataRoot <data-dir> -Version 2.4.0 -AsPending -Broken
& <install-dir>\Start-Dev.cmd  # 第一次：切换到假版本，failedStarts=1
# 等待假版本退出后再执行，不能连点
& <install-dir>\Start-Dev.cmd  # 第二次：failedStarts=2
# 再等假版本退出
& <install-dir>\Start-Dev.cmd  # 第三次：自动回到 2.3.0，主窗口显示一次回滚提示
```

预期：`failedVersions` 包含 `2.4.0`；回滚提示读取后 `rolledBackFrom` 清空；
健康后清理多余 `app-*`、`*.staging` 与旧更新包，保留 current、previous 和已有 pending。

`-Broken` 模拟数据库迁移前启动失败。要验收**迁移后回滚**，请另用已升级数据库结构但无法显示主窗口的测试版本：

- 选“是”：先另存 db、wal 和 shm 文件，再恢复迁移前备份。回滚前的数据保存在 `<DataRoot>\Roaming\Backups\update\AniMeido-rollback-from-*\`，迁移备份轮换时会保留该目录。
- 选“否”：保留新版本，再尝试启动两次。

独立模式启动器日志为 `<DataRoot>\Roaming\logs\launcher.log`（超过 1 MB 后轮换为 `launcher.1.log`）。
`--wait-pid <PID>` 最长等待 30 秒，超时不切换；当前安装已有主程序运行时只按 current 多开，不计失败。
安装模式和 安装快捷方式共用 AppUserModelID `AniMeido.Desktop`。版本切换后复验托盘与退出行为。Windows 通知设置与激活路径另行验收。

## 待确认测试库与独立数据调试

`ANIMEIDO_PENDING_REVIEW_FIXTURE_DIRECTORY` 指定测试库生成位置。输出到一个新根的 `<根>\Roaming\`，再用 `ANIMEIDO_DATA_ROOT=<根>` 直接调试桌面项目。以下示例不走启动器。
生成器拒绝覆盖已有目录；在第一次启动 App 前生成，不复制真实用户数据库。

```powershell
$previous = $env:ANIMEIDO_PENDING_REVIEW_FIXTURE_DIRECTORY
try {
    $env:ANIMEIDO_PENDING_REVIEW_FIXTURE_DIRECTORY = '<data-dir>\Roaming'
    dotnet test .\AniMeido.Tests --no-restore --filter FullyQualifiedName~GenerateSyntheticPendingReviewDatabase
} finally {
    $env:ANIMEIDO_PENDING_REVIEW_FIXTURE_DIRECTORY = $previous
}
$previousRoot = $env:ANIMEIDO_DATA_ROOT
try {
    $env:ANIMEIDO_DATA_ROOT = '<data-dir>'
    dotnet run --project .\AniMeido.Desktop\AniMeido.Desktop.csproj
} finally {
    $env:ANIMEIDO_DATA_ROOT = $previousRoot
}
```

维护者手动检查主窗口标题和托盘提示是否包含“（独立数据：<data-dir>）”，并在 `Roaming\logs` 中查找标明数据根目录的 Warning。
在“待确认记录”中处理一条测试记录。退出后用同一数据根重开，核对刚才的修改。不要用真实用户数据或注册表做对照。

## Uno 桌面开发安装

`New-DevInstall.ps1` 和 `Publish-Release.ps1` 默认选择 `AniMeido.Desktop`。已有命令仍可带 `-Uno`。主程序仍叫 `AniMeido.App.exe`，可选插件使用独立的 Uno 宿主 `PluginHost/AniMeido.PluginHost.exe`。基础安装不内置 Player。

在独立 Windows 测试账号或虚拟机中，为安装目录和数据目录各选一个新路径。从仓库根目录运行第一条命令生成安装目录，再由维护者执行第二条命令启动：

```powershell
.\Tools\New-DevInstall.ps1 -Root <install-dir> -DataRoot <data-dir> -Version 3.0.0-uno.1 -Uno
& <install-dir>\Start-Dev.cmd
```

正式发布由维护者手动触发 CI。请另用生成的安装包验收安装流程。

## 应用内更新本地签名源测试

维护者按开发安装方式准备独立 Windows 测试账号或虚拟机，指定安装根和必填的 `-DataRoot`。通过 `Start-Dev.cmd` 启动后，手动检查 Uno 桌面、托盘退出和版本切换。

### 测试密钥与编译开关

只有 `-p:AniMeidoUpdateTestSource=true` 定义 `UPDATE_TEST_SOURCE`，才编入测试公钥和本地映射处理器。
`New-DevInstall.ps1 -UpdateTestSource` 将属性传给 Updates 构建与 App 发布；正式发布不设此属性。
单独设置环境变量不能启用映射。普通安装只接受内置生产公钥签名的清单，不接受本地测试签名。

本地更新与发布测试共用仓库外的测试私钥 `<test-keys>\update-test.pem`。同目录的 `update-test-public.txt` 是单行 SPKI Base64 公钥。
**测试私钥不进仓库、不放 CI、不复制到更新源目录，不输出其内容。**
换机器或遗失私钥时，在新的仓库外路径用签名工具生成密钥，再将公钥文件的单行内容填入
`AniMeido.Updates/UpdateTrustedKeys.cs` 的 `#if UPDATE_TEST_SOURCE` 分支，并重建测试安装：

```powershell
$keys = '<test-keys>'
$cache = Join-Path $env:USERPROFILE '.nuget\packages'
# 仅在需要新密钥时执行；已有目标文件会拒绝覆盖。
New-Item -ItemType Directory -Path $keys -Force | Out-Null
dotnet run --project .\Tools\AniMeido.UpdateSigner "-p:RestoreSources=$cache" -p:NuGetAudit=false -- keygen --private "$keys\new-update-test.pem" --public "$keys\new-update-test-public.txt"
```

### 准备安装、两个通道的包与签名清单

在仓库根目录使用 PowerShell 7.6 或更高版本，选择与测试公钥配套的 `update-test.pem`。
安装根必须为空或尚不存在。ZIP 须包含完整程序和 PluginHost，将 `AniMeido.App.exe` 直接放在 ZIP 根目录。

```powershell
$acceptance = '<acceptance-dir>'
$install = Join-Path $acceptance 'install'
$source = Join-Path $acceptance 'source'
$cache = Join-Path $env:USERPROFILE '.nuget\packages'
$private = '<test-keys>\update-test.pem'
$public = '<test-keys>\update-test-public.txt'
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
& (Join-Path $install 'Start-Dev.cmd')
```

映射根对应 URL 的 `/updates/`，所以两个目录是 `source/win-x64/stable/` 和 `source/win-x64/preview/`，
各包含 ZIP、release.json 和 release.json.sig。其他 URL 原样放行，请勿在本地验收清单填其他域名。
本地映射支持 Range；验签、包大小/哈希和解压仍走正式代码。可加 `--notes-file <UTF-8 文本>` 测试说明。
生成包/清单与签名工具仅操作本地文件；重新签名已存在文件须明确加 `--overwrite`。

### 主流程检查项

1. **stable**：2.2.0 启动提示 2.3.0；下载中取消一次，确认 `packages/<sha256>.zip.partial` 保留，
   再重试续传。可用较大的完整包便于点击取消；准备完成后 ZIP 已删除。
2. 选择“立即重启”：启动器等旧 PID 退出，切到 2.3.0；数据库初始化完成且主窗口调用 `Activate()` 后，
   `currentHealthy` 为 true，保留 current/previous，清理多余版本和已完成 ZIP。首帧显示、联网迁移和后台任务的完成时间需分别观察。
   `.partial` 最后修改时间在 14 天内保留，早于 14 天才删除。
3. **preview**：设置页切到预览版立即检查到 2.4.0-preview.1；下载后选“下次启动时更新”，
   current 不变、pending 已设置。完整退出，在同一 PowerShell 窗口通过 `Start-Dev.cmd` 启动，应切到预览版。
4. **切回 stable**：显示已是最新，不降级；切换通道不会撤销已经准备好的 pending。
5. **篡改清单**：在没有 pending 时改 release.json 一个字节、不重签。手动检查显示签名失败，
   提示不出现清单中的版本、说明或包地址；启动检查只记 Warning。之后还原原始字节或重签。
6. **非安装模式**：直接运行不在 `app-<版本> + state.json` 结构里的 AniMeido.App.exe，
   仍读 version.json 并通过浏览器下载；设置页不显示通道，显示旧安装方式说明。
7. **托盘常驻**：开启常驻后选择立即重启，确认主程序与 PluginHost 进程均已退出；
   新版本正常启动。启动器缺失/创建失败时提示错误，不退出主程序，pending 保留。
   `--wait-pid` 超过 30 秒由启动器提示手动关闭、不切换，下次启动仍可切换。

### 补充分支与回滚前数据

- 跳过 stable/preview 指定版本：启动不提示；手动仍提示，下载或稍后再说取消跳过。
- failedVersions 中的版本：启动不提示，手动检查警告“曾启动失败并回滚”，仍允许重试。
- 低于 minUpdatableFrom：提示官网重新安装，不能应用内安装。
- 下载、权限、磁盘和校验失败：对话框内显示原因/路径、重试与关闭，不残留后台下载。
  同名 app-* 已存在但不是 pending 时拒绝且不删除；SetPending 失败不改 current。
- 迁移后回滚产生 `Backups/update/AniMeido-rollback-from-*` 时，安装模式设置页显示来源版本/时间；
  打开文件夹仅查看所选目录；删除前确认，不能删除当前数据库、更新前备份或其他目录。
  没有数据时隐藏。安装模式已支持「恢复并重启」：检查确认框是否提示覆盖回退后新增的记录；确认后由启动器先另存当前数据库，再恢复所选数据。用测试记录核对结果及 `Backups/update/AniMeido-before-restore-*` 副本。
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
发布后通过「设置 → 插件管理 → 浏览在线插件目录」检查。桌面主程序发布工作流不代发插件目录。

## 完整安装包与本地发布（Publish-Release.ps1）

3.0.0 起使用 Uno 桌面版。脚本只生成产物，不安装、不启动、不上传。Windows CI 通过
`-PrepareForSigning` 生成待签名的清单和安装包，签名在独立的 Linux 任务完成。本地仍可显式传入 `-PrivateKey` 离线签名。

### 生产密钥：离线生成与保管（仅由维护者执行）

正式构建已内置 2026-10-04 准备的生产公钥。日常验收请使用测试密钥。
先确认配套私钥仍在离线介质中妥善保管。以下步骤仅供维护者首次准备密钥或换钥时亲自执行。切勿外泄私钥。

1. 在离线 Windows 环境预先准备 .NET SDK、签名工具与已有构建依赖。离线构建签名工具：

   ```powershell
   dotnet build .\Tools\AniMeido.UpdateSigner -c Release --no-restore
   ```

2. 将两个空的目标路径放在仓库外的离线介质中，用已构建的工具生成 ECDSA P-256 密钥。
   工具拒绝覆盖已有文件；不要把私钥路径指向仓库、CI 工作目录或云同步目录。

   ```powershell
   dotnet .\Tools\AniMeido.UpdateSigner\bin\x64\Release\net10.0\AniMeido.UpdateSigner.dll keygen --private <offline-keys>\update.pem --public <offline-keys>\update-public.txt
   ```

3. 只将公钥文件的单行 SPKI Base64 内容放到 `UpdateTrustedKeys.cs` 的 `#if UPDATE_TEST_SOURCE`
   之前，供普通与测试构建共同信任；保留测试公钥的条件编译分支。重新审查并提交公钥源码。
4. 私钥应离线妥善备份并自行确认可读性。
   CI 仅在 GitHub 的 `release-signing` 环境配置 `UPDATE_SIGNING_PEM`，只允许 `main` 分支。不要使用仓库级签名密钥；密钥不进源码、日志、构建附件或 R2。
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
在仓库根目录执行本地签名命令前，先换成待发布的版本号和实际私钥路径。**3.0.0 已发布，禁止重新打包覆盖线上产物。**

```powershell
pwsh -File .\Tools\Publish-Release.ps1 -Version 3.0.0 -Channel stable -PrivateKey <offline-keys>\update.pem -Notes .\release-notes.txt
pwsh -File .\Tools\Publish-Release.ps1 -Version 3.1.0-preview.1 -Channel preview -PrivateKey <offline-keys>\update.pem -Notes .\release-notes.txt -IsccPath '<Inno Setup 6>\ISCC.exe'
```

`-Notes` 可省略，使用简短的版本说明；自定义说明不能空白或超过 16000 字符。
stable 3.0.0 会强制加入安装位置迁移、应用内更新、旧版卸载、数据保留与 2.x 不再支持的说明。
`-MinUpdatableFrom` 默认 `3.0.0`。stable 不能带预发布后缀，preview 必须带；构建元数据不参与
更新版本比较，stable 的旧客户端 `latestVersion` 去掉构建元数据、仅保留三段数字。

本地签名模式：检查 SemVer/通道/干净工作区 → 发布 App（含 PluginHost）→ AOT 发布启动器 → 完整 ZIP
→ 生成清单/离线签名/用内置生产公钥验签 → 生成初始安装镜像与 Inno 安装包 → stable 的
`version.json` → 检查生产公钥存在、测试公钥/本地映射不存在 → 打印附件清单和 SHA-256。
普通构建显式设 `AniMeidoUpdateTestSource=false`，不会启用测试源。

输出在 `artifacts\release\<版本>\`：

- `AniMeido_setup_<版本>.exe`：完整按用户安装包；快捷方式和完成页运行固定启动器。
- `AniMeido-<版本>-win-x64.zip`：根级直接是 App 文件（包含 PluginHost），不包含启动器或安装状态。
- `release.json` 与 `release.json.sig`：更新清单及离线签名。
- `version.json`（仅 stable）：旧客户端清单，字段为 latestVersion、downloadUrl、releaseNotes、minAppVersion；
  minAppVersion 固定 `1.0.0`，latestVersion 仅三段数字，releaseNotes 非空。
- `install\`：启动器、`e_sqlite3.dll`、`app-<版本>\` 与初始 `state.json`；previous/pending 为空，currentHealthy 为 false。
  `launcher\` 和 `release-notes.txt` 仅供本地打包使用，发布附件时跳过。

只编译已有镜像时，安装脚本不含本机绝对路径，三个参数均由编译命令传入：

```powershell
& '<Inno Setup 6>\ISCC.exe' '/DAppVersion=3.0.0' '/DInstallImage=<payload-dir>\install' '/DOutputDirectory=<payload-dir>' .\Installer\AniMeido.iss
```

### 在 Actions 触发发布

1. 将发布提交推送到 `main`。版本取自 `Directory.Build.props`；提交必须包含对应的 `docs-public/release-notes-<版本>.md`。确认该提交的 push CI 通过。
2. 打开 **Actions → Release to R2 → Run workflow**，选择 `main`。也可执行 `gh workflow run release-to-r2.yml --ref main`。无需先建 tag 或 GitHub Release。
3. Windows 构建安装包和更新 ZIP。签名任务只签本次构建的 `release.json`，使用 `release-signing` 环境的 `UPDATE_SIGNING_PEM`。上传任务重新验签、核对 ZIP 并检查 R2 通道版本。测试、公钥校验或版本检查失败时不会切换更新通道。
4. CI 将安装包传到 R2 根目录，ZIP 传到 `updates/win-x64/<stable 或 preview>/`；最后传签名，再传清单。稳定版和预览版使用不同通道。此签名只覆盖更新清单，Windows 安装包未做 Authenticode 签名。
5. 如果上传中断，在同一次运行点 **Re-run failed jobs**，复用原产物；不要重新构建同一版本替换线上包。Actions 附件保留 14 天。稳定版上传后，CI 从公网完整下载本次安装包，与本次构建逐字节比对，并确认公网 stable 清单已经切到本版。成功后只更新官网仓库 `XAN9xXx/animeido.com` 的 `main:version.json`，沿用该次构建的更新说明。下载、核对或推送失败时不会强推；重跑不会降级或产生空提交。预览版跳过整个官网任务。
6. 单独核对官网中英文首页显示的版本、下载地址和实际安装包。工作流不会改首页内写死的版本或链接，也不创建 GitHub Release、不发布插件目录；这些入口须分别检查。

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
另按实际候选包复验托盘、快捷键、PluginHost 完整退出和 Defender 更新耗时。
