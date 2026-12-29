# Bangumi 授权中转

Bangumi 授权中转是一个独立的 ASP.NET Core 10 服务，只负责中转 OAuth 授权流程。服务按单实例运行，进行中的授权会话保存在内存中；重启后未完成的登录需重新发起，已登录设备不受影响。

## 部署步骤（Linux x64）

1. 使用 .NET 10 SDK 发布服务（目标机器需安装 `Microsoft.AspNetCore.App 10.*` 运行时）：

   ```sh
   dotnet publish Tools/BangumiRelay/BangumiRelay.csproj -c Release --no-self-contained -p:UseAppHost=false -o ./artifacts/bangumi-relay
   ```

   将输出文件放到 `/opt/animeido-bangumi-relay/`。

2. 创建仅 root 可访问的目录 `/etc/animeido-bangumi-relay`（权限 `0700`），放入两个权限为 `0600` 的文件：
   - `client.env`：写入 `BANGUMI_CLIENT_ID=<你的应用 ID>`；
   - `worker-key`：写入用于调用出站 Worker 的 64 位小写十六进制随机密钥。

   中转服务本身不保存 Bangumi App Secret，通过 systemd 的 `LoadCredential` 读取 `worker-key`。

3. 将同目录的 `animeido-bangumi-relay.service` 安装到 `/etc/systemd/system/`，执行 `systemctl daemon-reload` 与 `systemctl enable --now animeido-bangumi-relay`。服务仅监听 `127.0.0.1:18766`。

4. 将同目录的 `nginx.conf` 加入 Nginx 配置并重载，把公网 HTTPS 入口 `auth.animeido.com` 转发到 `http://127.0.0.1:18767`。边缘节点需关闭缓存，不要记录查询串或请求体，也不要对桌面 API 路径开启会拦截非浏览器请求的质询页面。

5. 将同目录的 `egress.mjs` 部署为 Cloudflare Worker，绑定精确路由 `https://auth.animeido.com/_egress/bangumi/token`（关闭 `workers.dev`、预览 URL 和调用日志），配置以下变量：
   - `RELAY_IP`：中转服务器的固定出站 IPv4；
   - `RELAY_KEY_SHA256`：`worker-key`（64 个 ASCII 字符，不含换行）的 SHA-256 十六进制摘要；
   - `BANGUMI_CLIENT_ID`：Bangumi 应用 ID；
   - `BANGUMI_CLIENT_SECRET`（加密 Secret）：Bangumi 应用密钥。

6. 在 Bangumi 开放平台将应用回调地址配置为 `https://auth.animeido.com/bangumi/callback`。

## 验证与运行参数

- **接口检查**：`GET /bangumi/callback` 不带参数应返回 `400`，未定义路径返回 `404`；`/bangumi/start`、`/bangumi/redeem`、`/bangumi/refresh` 仅接受 `POST`。
- **超时与限流**：等待授权回调最长 5 分钟；回调成功后一次性票据有效期为 55 秒且仅可使用一次。内存最多同时保留 256 个授权会话；四个中转接口共享令牌桶限流（突发 120 次，每 10 秒补充 30 次，超限返回 `429`）。
- **本地测试**：
  - Worker 单元测试：`node --test Tools/BangumiRelay/egress.test.mjs`
  - 插件与中转联调测试：`dotnet test AniMeido.Plugin.Bangumi.Tests`（测试使用临时回环端口模拟上游，无需真实密钥）。
