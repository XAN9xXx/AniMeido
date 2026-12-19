# Bangumi 授权中转

中转是独立的 ASP.NET Core 10 服务，无需 Python、数据库、资料 API 或反馈收件箱。**只运行一个实例。** 进行中的授权保存在内存里，服务重启后需要重新发起。已经登录的设备可以继续使用。

## 部署（Linux x64，维护者执行）

1. 用 .NET 10 SDK 执行下面的发布命令。将输出放在服务器的 `/opt/animeido-bangumi-relay/`。服务器需要 ASP.NET Core 10 运行时，`dotnet --list-runtimes` 应能看到 `Microsoft.AspNetCore.App 10.*`。服务文件默认 dotnet 在 `/usr/bin/dotnet`。
   ```sh
   dotnet publish Tools/BangumiRelay/BangumiRelay.csproj -c Release --no-self-contained -p:UseAppHost=false -o ./artifacts/bangumi-relay
   ```
2. 建立仅 root 可读的目录 `/etc/animeido-bangumi-relay`（0700）。其中 `client.env` 只写 `BANGUMI_CLIENT_ID=你的应用ID`；`worker-key` 只存调用 Worker 的随机 64 位小写十六进制字符串（两个文件均 0600）。用安全编辑器录入，不把值写在命令行。示例 unit 通过 systemd 的 LoadCredential 把调用凭据交给服务；阿里云不保存 Bangumi App Secret。
3. 将本目录的 `animeido-bangumi-relay.service` 安装到 `/etc/systemd/system/`，执行 `systemctl daemon-reload` 和 `systemctl enable --now animeido-bangumi-relay`。服务只监听 `127.0.0.1:18766`，不开放防火墙端口。
4. 将本目录的 `nginx.conf` 作为独立 server 加入 Nginx，检查 `nginx -t` 后重载。HTTPS 隧道添加单独的 hostname `auth.animeido.com`，转发至 `http://127.0.0.1:18767`，DNS 指向该隧道。不要改用资料或反馈的 hostname。边缘配置绕过缓存，勿启用请求查询串和正文采集，亦勿启用会拦截桌面请求的交互式挑战。
5. 部署同目录的 `egress.mjs` 为模块 Worker，仅绑定精确路由 `https://auth.animeido.com/_egress/bangumi/token`。关闭 workers.dev、预览 URL 和调用日志。配置 RELAY_IP（阿里云固定出站 IPv4）、RELAY_KEY_SHA256（worker-key 的 64 个 ASCII 字符，不含换行的 SHA-256 十六进制摘要）、BANGUMI_CLIENT_ID；将 BANGUMI_CLIENT_SECRET 作为加密 Secret 录入。Worker 仅向 Bangumi 的令牌端点发请求，拒绝重定向、其他目标与未知表单字段。
6. 在 Bangumi 应用设置把回调改为 **https://auth.animeido.com/bangumi/callback**。这一步会影响同一个 App ID 的旧本机预览，建议新入口可达后再改。在独立实例安装新插件，走一次真实浏览器授权、重开窗口和断开连接。未完成这些步骤前不要签发插件目录。

## 上线检查

- 检查路由时只看状态码，保持详细日志关闭。未触发限流时，`GET /bangumi/callback` 不带参数应返回 400，未配置的路径（如 `GET /`）应由 Nginx 返回 404。`/bangumi/start`、`/bangumi/redeem` 和 `/bangumi/refresh` 只接受 POST。
- 用测试账号发起连接。只在 Bangumi 官方站授权。成功后浏览器带着本次登录的校验值和一次性票据回到本机。插件凭票据和本次登录的随机证明向中转领取令牌。禁止将授权码、票据或令牌粘贴到工单或聊天。
- 中转等待授权回调最多 5 分钟；成功回调后，票据有效期重新计为 55 秒，只能领取一次。插件从发起登录到换取令牌的总超时为 5 分钟。内存中同时最多 256 次授权；四个中转接口共用令牌桶，突发最多 120 次、每 10 秒补充 30 次，超限返回 429。
- Worker 离线测试：`node --test Tools/BangumiRelay/egress.test.mjs`。合成联调：`dotnet test AniMeido.Plugin.Bangumi.Tests`。测试开临时回环端口，模拟 Bangumi 上游，不需要真实应用密钥，也不会访问用户数据。
