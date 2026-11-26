# 外站账号：Bangumi（独立预览）

可选插件，侧栏与设置中的「外站账号」打开同一个窗口。目前仍只在设置了绝对路径 `ANIMEIDO_DATA_ROOT` 的验收实例开放连接。0.1.4 访问 `https://auth.animeido.com`；用户不需要 Python、应用密钥或常驻的本机服务。首次登录和续期需要线上中转就绪。

- 登录：在浏览器中通过 Bangumi 授权。回到本机随机端口的是一次性票据；插件凭票据及发起时生成的一次性校验换取令牌。昵称和头像从 Bangumi 读取。
- 0.1.5 在账号页提供「我的动画收藏」。主动进入时才向 Bangumi 读取本人动画收藏，可按状态筛选并翻页；不修改收藏，也不导入本地库。
- 已保存凭据沿用当前 Windows 用户的加密存储。断开仅清除本机凭据，不会修改收藏或撤销网站端授权。
- 离线联调：`dotnet test AniMeido.Plugin.Bangumi.Tests`；打包：`dotnet build Plugins/AniMeido.Plugin.Bangumi -c Release -t:PackPlugin`。
- [C# 中转与部署说明](../../Tools/BangumiRelay/README.md)。密钥只配置在服务端，不进插件、日志或版本库。
