# ShiroBot.Plugin.AppIdQuery

ShiroBot 原生 QQ 客户端 AppID 查询插件，版本为 1.3.0。通过适配器的 IQRawMessageApi 读取原始消息，Lagrange 优先返回实时缓存。

## 命令

- `appid` / `#appid` / `subid` / `#subid` 读取当前（或被引用）消息的原始 Protobuf，获取 `from_instid` 对应的客户端 AppID。
- `#appid 537413087` / `#subid 537413087`：直接查询指定 AppID。

返回 JSON，包含 `sub_appid`。未配置版本查询地址时仅返回 `{"sub_appid": 537413087}`；
在插件配置中填写「版本查询地址」后，会请求该地址并额外返回 `ver`。
NT 消息头字段 4 `from_instid` 对应 ICQQ 的 `sender.sub_id`。
字段 3 `from_appid` 通常是 1001，本插件不会用它代替缺失的客户端编号。
私聊或历史回包可能没有 `from_instid`，此时会提示缺失。

## 依赖

- ShiroBot 1.0.6+（`ShiroBot.SDK` 1.0.6，QQ Model ABI 1.4.0.0）。
- 当前适配器需实现 `IQRawMessageApi`（LagrangeAdapter 已实现）。
- 插件不再内置版本查询地址，需要在配置中自行填写后才能查询版本。

## 构建与安装

```bash
dotnet build -c Release
```

构建需要 .NET 11 SDK。将 `bin/Release/net11.0/ShiroBot.Plugin.AppIdQuery.dll`（或打包后的 `ShiroBot.Plugin.AppIdQuery.zip`）
上传到 ShiroBot Dashboard 的插件页面安装。

## 离线测试

```bash
dotnet run --project tests/AppIdQueryChecks -c Release
```
