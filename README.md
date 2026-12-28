# ShiroBot.Plugin.AppIdQuery

ShiroBot 原生 QQ 客户端 AppID 查询插件，版本为 1.2.0。通过适配器的 IQRawMessageApi 读取原始消息，Lagrange 优先返回实时缓存。

## 命令

- `appid` / `#appid` / `subid` / `#subid` 读取当前（或被引用）消息的原始 Protobuf，返回消息发送端的客户端 AppID（`from_instid`）。
- `#appid 537413087` / `#subid 537413087`：直接返回指定 AppID。

返回 JSON，仅包含 `sub_appid`，不查询客户端版本。
NT 消息头字段 4 `from_instid` 对应 ICQQ 的 `sender.sub_id`。
字段 3 `from_appid` 通常是 1001，本插件不会用它代替缺失的客户端编号。
私聊或历史回包可能没有 `from_instid`，此时会提示缺失。

## 依赖

- ShiroBot 1.0.6+（`ShiroBot.SDK` 1.0.6，QQ Model ABI 1.4.0.0）。
- 当前适配器需实现 `IQRawMessageApi`（LagrangeAdapter 已实现）。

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

本版本在服务器已有 AppIdQuery 1.1.0 基础上移除了版本查询接口，仅显示 AppID，保留原插件标识。
