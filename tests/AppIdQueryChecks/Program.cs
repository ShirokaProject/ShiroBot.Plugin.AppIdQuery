using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using ShiroBot.Model.QQ;
using ShiroBot.Plugin.AppIdQuery;
using ShiroBot.SDK.Abstractions;
using ShiroBot.SDK.Config;
using ShiroBot.SDK.Core;
using ShiroBot.SDK.Models;
using ShiroBot.SDK.Plugin;

if (args.Length >= 2 && args[0] == "--version-server")
{
    // Tiny local HTTP server for VersionLookup end-to-end tests: /ok, /notfound, /bad, /wrongid, /error
    var port = int.Parse(args[1]);
    var listener = new TcpListener(IPAddress.Loopback, port);
    listener.Start();
    Console.WriteLine("ready");
    var done = new ManualResetEventSlim();
    _ = Task.Run(async () =>
    {
        while (!done.IsSet)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(); }
            catch { break; }
            using var connection = client;
            await using var socket = client.GetStream();
            using var reader = new StreamReader(socket, Encoding.ASCII, leaveOpen: true);
            var request = await reader.ReadLineAsync();
            if (request is null) continue;
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
            var url = new Uri("http://127.0.0.1" + request.Split(' ')[1]);
            var path = url.AbsolutePath;
            var query = url.Query.Split("subid=").Last();
            var status = 200;
            string body;
            switch (path)
            {
                case "/ok":
                    body = "{\"code\":200,\"data\":{\"sub_appid\":" + query + ",\"ver\":\"Android 9.5.0.44475 GuanWang\"}}";
                    break;
                case "/notfound":
                    body = "{\"code\":404}";
                    break;
                case "/wrongid":
                    body = "{\"code\":200,\"data\":{\"sub_appid\":1,\"ver\":\"x\"}}";
                    break;
                case "/bad":
                    body = "{\"code\":500,\"msg\":\"down\"}";
                    break;
                case "/oversize":
                    body = "{\"code\":200,\"data\":{\"sub_appid\":" + query + ",\"ver\":\"" + new string('a', 4 * 1024 * 1024 + 16) + "\"}}";
                    break;
                default:
                    status = 404;
                    body = "{}";
                    break;
            }
            var bytes = Encoding.UTF8.GetBytes(body);
            var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            await socket.WriteAsync(header);
            await socket.WriteAsync(bytes);
        }
    });
    await Task.Delay(Timeout.Infinite);
    return 0;
}

var failures = new List<string>();
void Check(bool condition, string name)
{
    if (!condition) failures.Add(name);
}

// Local end-to-end HTTP checks must not go through an environment proxy.
foreach (var name in new[] { "http_proxy", "https_proxy", "HTTP_PROXY", "HTTPS_PROXY", "all_proxy", "ALL_PROXY" })
    Environment.SetEnvironmentVariable(name, null);

// ---------------------------------------------------------------------------
// Unit checks: protobuf routing_head + debug text + command parsing
// ---------------------------------------------------------------------------

// 1. routing_head.from_appid / from_instid extracted from Msg.field1
{
    var routingHead = Proto(FieldVarint(3, 537413087), FieldVarint(4, 9));
    var contentHead = Proto(FieldVarint(5, 42));
    var msg = Concat(FieldBytes(1, routingHead), FieldBytes(2, contentHead));
    var ok = RawProtoReader.TryDecodeRoutingHead(msg, out var sender);
    Check(ok, "decode returns true");
    Check(sender.AppId == 537413087, "from_appid extracted");
    Check(sender.InstId == 9, "from_instid extracted");
}

// 2. appid only, unknown fields skipped (varint, fixed32, fixed64, length-delimited, group)
{
    var routingHead = Proto(FieldBytes(2, Encoding.UTF8.GetBytes("uid")), FieldVarint(3, 537200848),
        FieldVarint(8, 1234));
    var unknown = Concat(
        FieldVarint(900, 7),
        FieldFixed32(901, 1),
        FieldFixed64(902, 2),
        FieldBytes(903, [1, 2, 3]),
        FieldGroup(904, FieldVarint(1, 5)));
    var msg = Concat(FieldBytes(1, routingHead), unknown, FieldBytes(2, Proto(FieldVarint(5, 1))));
    var ok = RawProtoReader.TryDecodeRoutingHead(msg, out var sender);
    Check(ok, "unknown fields decode returns true");
    Check(sender.AppId == 537200848, "appid after skipping unknown fields");
    Check(sender.InstId is null, "absent instid stays null");
}

// 3. appid = 0 is present but zero
{
    var msg = FieldBytes(1, Proto(FieldVarint(3, 0)));
    Check(RawProtoReader.TryDecodeRoutingHead(msg, out var sender), "zero appid decodes");
    Check(sender.AppId == 0, "zero appid value kept");
}

// 4. no routing head -> appid/instid null
{
    var msg = FieldBytes(2, Proto(FieldVarint(5, 1)));
    Check(RawProtoReader.TryDecodeRoutingHead(msg, out var sender), "message without routing head decodes");
    Check(sender.AppId is null && sender.InstId is null, "no appid in non-routing message");
}

// 5. truncated protobuf rejected
{
    var bad = new byte[] { 0x0A, 0x05, 0x18 };
    Check(!RawProtoReader.TryDecodeRoutingHead(bad, out _), "truncated protobuf rejected");
}

// 6. debug text extraction (Lagrange RawMessageReport format)
{
    var routingHead = Proto(FieldVarint(3, 537345891));
    var payload = FieldBytes(1, routingHead);
    var b64 = Convert.ToBase64String(payload);
    var report = "== QQ 原始 Protobuf 消息 42 ==\nScene: Group; Peer: 100; Bytes: 10\n" +
                 "trpc.msg.olpush.Msg {\n  1 routing_head (RoutingHead): ...\n}\n" +
                 "-- 原始 Msg / Base64 --\n" + b64;
    Check(RawProtoReader.TryReadAppId(report, out var sender), "report extraction succeeds");
    Check(sender.AppId == 537345891, "report appid matches");

    var withCrLf = report.Replace("\n", "\r\n");
    Check(RawProtoReader.TryReadAppId(withCrLf, out var crlf) && crlf.AppId == 537345891, "CRLF report works");

    Check(!RawProtoReader.TryReadAppId("no base64 here", out _), "missing base64 rejected");
    Check(RawProtoReader.TryReadAppId(report + "\n", out var trailing) && trailing.AppId == 537345891,
        "trailing newline tolerated");
    Check(!RawProtoReader.TryReadAppId(report.Replace(b64, "%%%"), out _), "invalid base64 rejected");

    var originalStyle = "Original bytes: " + b64;
    Check(RawProtoReader.TryReadAppId(originalStyle, out var alt) && alt.AppId == 537345891,
        "alternate Original bytes marker accepted");
}

// 7. command parsing
{
    Check(Plugin.TryParseCommand("#appid", out var d1) && d1 is null, "#appid matches");
    Check(Plugin.TryParseCommand("appid", out _), "appid without # matches");
    Check(Plugin.TryParseCommand("#AppID", out _), "case-insensitive matches");
    Check(Plugin.TryParseCommand("#subid 537413087", out var d2) && d2 == "537413087", "#subid with number");
    Check(Plugin.TryParseCommand("  #appid   123  ", out var d3) && d3 == "123", "whitespace trimmed");
    Check(Plugin.TryParseCommand("#appid123", out var d4) && d4 == "123", "number without space accepted");
    Check(!Plugin.TryParseCommand("#appid abc", out _), "non-numeric argument not matched");
    Check(!Plugin.TryParseCommand("hello", out _), "unrelated text not matched");
}

// ---------------------------------------------------------------------------
// End-to-end checks through the plugin with a fake host context
// ---------------------------------------------------------------------------

var replyCapture = new List<string>();
var config = new PluginConfig
{
    Enabled = true,
    ApiBaseUrl = "",
    TimeoutSeconds = 1
};
var rawApi = new FakeRawApi();
var context = FakeContext.Create(rawApi, config, replyCapture);

var plugin = new Plugin();
await plugin.OnLoad(context);
var subscriber = (IBotEventSubscriber)plugin;

async Task<string> Run(MessageEvent message)
{
    replyCapture.Clear();
    await subscriber.OnEventAsync(message);
    return replyCapture.Count == 0 ? "" : replyCapture[0];
}

MessageEvent Group(string text, string messageId = "42") => new()
{
    Platform = "qq", InstanceId = "qq-main", SelfId = "999", MessageId = messageId,
    Channel = Channel.Group("100"), Sender = new User("123"),
    Segments = [new TextSegment(text)]
};

// appid present in raw debug text; default empty URL -> appid only
{
    rawApi.Result = RawReport(1001, 537413087);
    var reply = await Run(Group("#appid"));
    Check(reply == "{\"sub_appid\":537413087}", "empty URL returns appid only");
    Check(!reply.Contains("ver"), "no version field without configured URL");
    Check(!reply.Contains("1001"), "from_appid not used as client subid");
}

// configured URL unreachable -> appid + fallback version text
{
    config.ApiBaseUrl = "http://127.0.0.1:1/";
    rawApi.Result = RawReport(1001, 537413087);
    var reply = await Run(Group("#appid"));
    Check(reply.Contains("\"sub_appid\":537413087"), "from_instid used for version lookup");
    Check(reply.Contains("\"ver\":"), "version API failure returns JSON");
    config.ApiBaseUrl = "";
}

// quoted message is queried instead of the command itself
{
    rawApi.Result = RawReport(1001, 537200848);
    rawApi.Requests.Clear();
    var quote = Group("#appid");
    quote = quote with
    {
        Segments = [new QuoteSegment("41"), new TextSegment("#appid")]
    };
    var reply = await Run(quote);
    Check(rawApi.Requests.SequenceEqual(["41"]), "quoted message id used for raw lookup");
    Check(reply.Contains("\"sub_appid\":537200848"), "quoted message appid surfaced");
    Check(!reply.Contains("InstID"), "absent inst id omitted");
}

// no raw API implemented by adapter
{
    var noRawPlugin = new Plugin();
    var noRawContext = FakeContext.Create(null, config, replyCapture);
    await noRawPlugin.OnLoad(noRawContext);
    replyCapture.Clear();
    await ((IBotEventSubscriber)noRawPlugin).OnEventAsync(Group("#appid"));
    Check(replyCapture[0].Contains("未提供原始消息接口"), "missing IQRawMessageApi reported");
    await noRawPlugin.OnUnload();
}

// raw API throws NotSupportedException (temp session without cache)
{
    rawApi.Result = null;
    rawApi.Failure = new NotSupportedException();
    var reply = await Run(Group("#appid"));
    Check(reply.Contains("不支持读取原始消息"), "NotSupportedException reported");
    rawApi.Failure = null;
}

// raw API returns null
{
    rawApi.Result = null;
    var reply = await Run(Group("#appid"));
    Check(reply.Contains("未找到原始消息数据"), "null raw text reported");
}

// raw text has no base64 marker
{
    rawApi.Result = "some debug text without base64";
    var reply = await Run(Group("#appid"));
    Check(reply.Contains("解析失败"), "invalid raw protobuf reported");
}

// appid zero
{
    rawApi.Result = RawReport(0, null);
    var reply = await Run(Group("#appid"));
    Check(reply.Contains("未携带客户端 from_instid"), "missing client subid reported");
}

// explicit numeric query without raw API dependency
{
    rawApi.Result = RawReport(1001, null);
    var reply = await Run(Group("#appid"));
    Check(reply.Contains("未携带客户端 from_instid"), "protocol app id 1001 cannot replace client subid");
}

{
    var overflow = FieldBytes(1, Proto(FieldVarint(4, (ulong)uint.MaxValue + 537413088)));
    Check(!RawProtoReader.TryDecodeRoutingHead(overflow, out _), "overflowing client subid rejected");
}

{
    rawApi.Result = "should not be called";
    var reply = await Run(Group("#appid 537413087"));
    Check(reply == "{\"sub_appid\":537413087}", "explicit appid echoed without URL");
}

// non-QQ platform stays silent
{
    var reply = await Run(Group("#appid") with { Platform = "telegram" });
    Check(reply == "", "non-QQ platform ignored");
}

// QQ official platform is routed but has no raw message API
{
    var reply = await Run(Group("#appid") with { Platform = "qq-official" });
    Check(reply.Contains("仅 QQ 平台可用"), "qq-official platform explained");
}

// disabled config
{
    config.Enabled = false;
    var reply = await Run(Group("#appid"));
    Check(reply == "", "disabled plugin stays silent");
    config.Enabled = true;
}

// invalid explicit appid
{
    var reply = await Run(Group("#appid 0"));
    Check(reply.Contains("1～4294967295"), "zero explicit appid rejected");
}

await plugin.OnUnload();

// ---------------------------------------------------------------------------
// VersionLookup end-to-end against a local HTTP server
// ---------------------------------------------------------------------------
{
    var port = 18000 + Random.Shared.Next(0, 1000);
    var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, $"{typeof(Program).Assembly.Location} --version-server {port}")
    {
        RedirectStandardOutput = true
    };
    // Re-invoke the current AppIdQueryChecks binary via `dotnet <dll>` style when running through `dotnet run`.
    psi = new System.Diagnostics.ProcessStartInfo
    {
        FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
        ArgumentList = { typeof(Program).Assembly.Location, "--version-server", port.ToString() },
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };
    using var server = System.Diagnostics.Process.Start(psi)!;
    if (await server.StandardOutput.ReadLineAsync() != "ready")
        throw new Exception("测试 HTTP 服务无法启动 " + await server.StandardError.ReadToEndAsync());

    var baseUrl = $"http://127.0.0.1:{port}/ok";
    var ok = await VersionLookup.LookupAsync(baseUrl, 5, 537413087, CancellationToken.None);
    Check(ok.Found && ok.Version == "Android 9.5.0.44475 GuanWang", "version lookup returns ver");

    var notFound = await VersionLookup.LookupAsync($"http://127.0.0.1:{port}/notfound", 5, 537413087, CancellationToken.None);
    Check(!notFound.Found, "404 response -> not found");

    var threwWrong = false;
    try { await VersionLookup.LookupAsync($"http://127.0.0.1:{port}/wrongid", 5, 537413087, CancellationToken.None); }
    catch { threwWrong = true; }
    Check(threwWrong, "mismatched sub_appid rejected");

    var threwBad = false;
    try { await VersionLookup.LookupAsync($"http://127.0.0.1:{port}/bad", 5, 537413087, CancellationToken.None); }
    catch { threwBad = true; }
    Check(threwBad, "non-200 code rejected");

    var threwOversize = false;
    try { await VersionLookup.LookupAsync($"http://127.0.0.1:{port}/oversize", 5, 537413087, CancellationToken.None); }
    catch { threwOversize = true; }
    Check(threwOversize, "oversized body rejected");

    server.Kill(true);
}

if (failures.Count > 0)
{
    Console.Error.WriteLine("FAILED: " + string.Join("; ", failures));
    return 1;
}

Console.WriteLine("AppIdQuery checks passed: protobuf routing_head decoding, unknown-field skipping, debug-text base64 extraction, command parsing and plugin end-to-end behavior.");
return 0;

// ---------------------------------------------------------------------------
// helpers
// ---------------------------------------------------------------------------

static string RawReport(uint appId, uint? instId)
{
    var routing = instId is { } inst
        ? Proto(FieldVarint(3, appId), FieldVarint(4, inst))
        : Proto(FieldVarint(3, appId));
    var payload = FieldBytes(1, routing);
    return "== QQ 原始 Protobuf 消息 42 ==\nScene: Group; Peer: 100; Bytes: 10\n" +
           "trpc.msg.olpush.Msg {\n}\n-- 原始 Msg / Base64 --\n" + Convert.ToBase64String(payload);
}

static byte[] EncodeVarint(ulong value)
{
    var bytes = new List<byte>();
    do
    {
        var b = (byte)(value & 0x7F);
        value >>= 7;
        if (value != 0) b |= 0x80;
        bytes.Add(b);
    } while (value != 0);
    return bytes.ToArray();
}

static byte[] Proto(params byte[][] fields) => fields.SelectMany(f => f).ToArray();

static byte[] FieldVarint(int number, ulong value) => Concat(EncodeVarint((ulong)((number << 3) | 0)), EncodeVarint(value));

static byte[] FieldFixed32(int number, uint value)
{
    var head = EncodeVarint((ulong)((number << 3) | 5));
    var body = BitConverter.GetBytes(value);
    if (!BitConverter.IsLittleEndian) Array.Reverse(body);
    return Concat(head, body);
}

static byte[] FieldFixed64(int number, ulong value)
{
    var head = EncodeVarint((ulong)((number << 3) | 1));
    var body = BitConverter.GetBytes(value);
    if (!BitConverter.IsLittleEndian) Array.Reverse(body);
    return Concat(head, body);
}

static byte[] FieldBytes(int number, byte[] value) =>
    Concat(EncodeVarint((ulong)((number << 3) | 2)), EncodeVarint((ulong)value.Length), value);

static byte[] FieldGroup(int number, params byte[][] fields) =>
    Concat(EncodeVarint((ulong)((number << 3) | 3)), Proto(fields), EncodeVarint((ulong)((number << 3) | 4)));

static byte[] Concat(params byte[][] arrays)
{
    var result = new byte[arrays.Sum(a => a.Length)];
    var offset = 0;
    foreach (var a in arrays)
    {
        Buffer.BlockCopy(a, 0, result, offset, a.Length);
        offset += a.Length;
    }
    return result;
}

internal sealed class FakeRawApi : IQRawMessageApi
{
    internal string? Result { get; set; }
    internal Exception? Failure { get; set; }
    internal List<string> Requests { get; } = [];

    public Task<string?> GetRawMessageAsync(QMessageScene scene, string peerId, string messageId,
        CancellationToken cancellationToken = default)
    {
        Requests.Add(messageId);
        return Failure is null ? Task.FromResult(Result) : Task.FromException<string?>(Failure);
    }
}

public class DispatchProxyBase : DispatchProxy
{
    private Func<MethodInfo, object?[], object?> _invoke = null!;

    public static T Create<T>(Func<MethodInfo, object?[], object?> invoke) where T : class
    {
        var result = Create<T, DispatchProxyBase>();
        ((DispatchProxyBase)(object)result)._invoke = invoke;
        return result;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        _invoke(targetMethod!, args ?? []);
}

internal static class FakeContext
{
    internal static IBotContext Create(IQRawMessageApi? raw, PluginConfig config, List<string> replies)
    {
        var configContext = DispatchProxyBase.Create<IConfigContext>((method, _) =>
            method.Name == "Load" ? config : throw new Exception("Unexpected config operation"));

        var messageContext = DispatchProxyBase.Create<IMessageContext>((method, args) =>
        {
            if (method.Name == "ReplyAsync")
            {
                var text = args[1] is string s ? s
                    : string.Concat(((IReadOnlyList<MessageSegment>)args[1]!).OfType<TextSegment>().Select(x => x.Text));
                replies.Add(text);
                return Task.FromResult(new SentMessage("sent"));
            }
            throw new Exception("Unexpected message operation: " + method.Name);
        });

        return DispatchProxyBase.Create<IBotContext>((method, _) => method.Name switch
        {
            "get_Config" => configContext,
            "get_Message" => messageContext,
            "GetAdapterExtension" => raw,
            _ => throw new Exception("Unexpected context operation: " + method.Name)
        });
    }
}
