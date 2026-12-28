using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Encodings.Web;
using ShiroBot.Model.QQ;
using ShiroBot.SDK.Abstractions;
using ShiroBot.SDK.Config;
using ShiroBot.SDK.Core;
using ShiroBot.SDK.Models;
using ShiroBot.SDK.Plugin;

[assembly: RequiresShiroBotPackage("shirobot.model.qq", MinimumVersion = "1.0.6")]

namespace ShiroBot.Plugin.AppIdQuery;

[BotPlugin(
    "ShiroBot.Plugin.AppIdQuery",
    Name = "AppID查询",
    Version = "1.3.0",
    Author = "ZCode",
    Description = "查询 QQ 消息发送端的 AppID 及对应客户端版本")]
public sealed class Plugin : PluginBase<PluginConfig>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly Regex CommandRegex = new(
        @"^#?(?:appid|subid)(?:\s*(\d+))?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    protected override void ConfigureRoutes()
    {
        AllCommands.MapWhen(
            message => message.Platform is "qq" or "qq-official" &&
                       CommandRegex.IsMatch(message.GetPlainText().Trim()),
            "#appid / #subid（QQ）",
            HandleCommandAsync);
    }

    internal static bool TryParseCommand(string text, out string? digits)
    {
        digits = null;
        var match = CommandRegex.Match(text.Trim());
        if (!match.Success) return false;
        if (match.Groups[1].Success) digits = match.Groups[1].Value;
        return true;
    }

    private async Task HandleCommandAsync(MessageEvent message)
    {
        if (!Settings.Enabled) return;

        if (!TryParseCommand(message.GetPlainText(), out var digits)) return;

        string reply;
        if (digits is not null)
        {
            reply = uint.TryParse(digits, out var id) && id != 0
                ? await DescribeVersionAsync(id)
                : "AppID 应为 1～4294967295 的整数，例如 #appid 537413087";
        }
        else
        {
            reply = await DescribeSenderAsync(message);
        }

        await Context.Message.ReplyAsync(message, reply);
    }

    private async Task<string> DescribeSenderAsync(MessageEvent message)
    {
        if (message.Platform != "qq")
            return "当前平台不支持读取发送端 AppID（仅 QQ 平台可用）";

        var rawApi = Context.GetAdapterExtension<IQRawMessageApi>();
        if (rawApi is null)
            return "当前适配器未提供原始消息接口（需要 ShiroBot 1.0.6+ 且使用支持 IQRawMessageApi 的适配器，如 LagrangeAdapter）";

        var quote = message.GetQuote();
        var targetId = quote?.MessageId ?? message.MessageId;
        var scene = ToScene(message.Channel.Type);

        string? debugText;
        try
        {
            debugText = await rawApi.GetRawMessageAsync(scene, message.Channel.Id, targetId);
        }
        catch (NotSupportedException)
        {
            return "当前会话不支持读取原始消息（临时会话仅支持已缓存消息）";
        }
        catch (Exception ex)
        {
            BotLog.Warning($"[AppIdQuery] 读取原始消息失败：{ex.GetType().Name}: {ex.Message}");
            return "读取原始消息失败，请稍后重试";
        }

        if (string.IsNullOrWhiteSpace(debugText))
            return "未找到原始消息数据";

        if (!RawProtoReader.TryReadAppId(debugText, out var sender))
            return "当前消息的原始 Protobuf 解析失败";

        if (sender.InstId is not { } subAppId || subAppId == 0)
            return "当前消息的原始 Protobuf 未携带客户端 from_instid";

        return await DescribeVersionAsync(subAppId);
    }

    private async Task<string> DescribeVersionAsync(uint id)
    {
        if (string.IsNullOrWhiteSpace(Settings.ApiBaseUrl))
            return JsonSerializer.Serialize(new { sub_appid = id }, JsonOptions);

        try
        {
            var result = await VersionLookup.LookupAsync(
                Settings.ApiBaseUrl,
                Settings.TimeoutSeconds,
                id,
                CancellationToken.None);
            var version = result.Found ? result.Version : "未知（版本库暂未收录）";
            return JsonSerializer.Serialize(new { sub_appid = id, ver = version }, JsonOptions);
        }
        catch (Exception ex)
        {
            BotLog.Warning($"[AppIdQuery] 版本查询失败：{ex.GetType().Name}: {ex.Message}");
            return JsonSerializer.Serialize(new { sub_appid = id, ver = "未知（版本数据源暂不可用）" }, JsonOptions);
        }
    }

    private static QMessageScene ToScene(ChannelType type) => type switch
    {
        ChannelType.Direct => QMessageScene.Friend,
        ChannelType.Other => QMessageScene.Temp,
        _ => QMessageScene.Group
    };
}

[ConfigModel]
public sealed class PluginConfig
{
    [ConfigField("是否响应 #appid / #subid。", Label = "启用", Group = "general", GroupLabel = "常规", GroupOrder = 10, Order = 10)]
    public bool Enabled { get; set; } = true;

    [ConfigField("版本查询接口的基础地址；留空则仅显示 AppID，不查询版本。", Label = "版本查询地址", Group = "general", GroupOrder = 20, Order = 20)]
    public string ApiBaseUrl { get; set; } = "";

    [ConfigField("请求版本接口的超时时间（秒）。", Label = "查询超时（秒）", Min = 1, Max = 30, Group = "general", GroupOrder = 30, Order = 30)]
    public int TimeoutSeconds { get; set; } = 6;
}
