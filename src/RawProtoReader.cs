using System.Globalization;
using System.Text.RegularExpressions;

namespace ShiroBot.Plugin.AppIdQuery;

internal readonly record struct SenderAppId(uint? AppId, uint? InstId);

/// <summary>
/// 从适配器返回的原始消息调试文本中提取 Base64，并按 NT Msg 的
/// trpc.msg.olpush.Msg 协议读取 routing_head.from_appid / from_instid。
/// </summary>
internal static class RawProtoReader
{
    private const int MaxRawBytes = 16 * 1024 * 1024;
    private static readonly Regex OriginalBytesPattern = new(
        @"(?:^-- 原始 Msg / Base64 --\r?\n|^Original (?:bytes|base64):\s*)([A-Za-z0-9+/]+={0,2})\s*$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool TryReadAppId(string debugText, out SenderAppId sender)
    {
        sender = default;
        if (string.IsNullOrWhiteSpace(debugText)) return false;

        var match = OriginalBytesPattern.Match(debugText);
        if (!match.Success || match.Groups[1].Length > (MaxRawBytes + 2) / 3 * 4) return false;

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(match.Groups[1].Value);
        }
        catch (FormatException)
        {
            return false;
        }

        if (bytes.Length is 0 or > MaxRawBytes) return false;
        return TryDecodeRoutingHead(bytes, out sender);
    }

    internal static bool TryDecodeRoutingHead(ReadOnlySpan<byte> msg, out SenderAppId sender)
    {
        sender = default;
        uint? appId = null;
        uint? instId = null;
        var offset = 0;
        while (offset < msg.Length)
        {
            if (!TryReadVarint(msg, ref offset, out var tag)) return false;
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (field == 0) return false;

            if (field == 1 && wire == 2)
            {
                if (!TryReadLength(msg, ref offset, out var length)) return false;
                var routing = msg.Slice(offset, (int)length);
                offset += (int)length;
                if (!TryReadRoutingHead(routing, ref appId, ref instId)) return false;
            }
            else if (wire == 4 || !TrySkipField(msg, ref offset, wire))
            {
                return false;
            }
        }

        sender = new SenderAppId(appId, instId);
        return true;
    }

    private static bool TryReadRoutingHead(ReadOnlySpan<byte> data, ref uint? appId, ref uint? instId)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            if (!TryReadVarint(data, ref offset, out var tag)) return false;
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (field == 0) return false;

            if (field is 3 or 4 && wire == 0)
            {
                if (!TryReadVarint(data, ref offset, out var value) || value > uint.MaxValue) return false;
                if (field == 3) appId = (uint)value;
                else instId = (uint)value;
            }
            else if (wire == 4 || !TrySkipField(data, ref offset, wire))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadLength(ReadOnlySpan<byte> data, ref int offset, out uint length)
    {
        if (!TryReadVarint(data, ref offset, out var value) || value > (ulong)(data.Length - offset))
        {
            length = 0;
            return false;
        }

        length = (uint)value;
        return true;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int offset, out ulong value)
    {
        value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (offset >= data.Length) return false;
            var b = data[offset++];
            if (shift == 63 && b > 1) return false;
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
        }

        return false;
    }

    private static bool TrySkipField(ReadOnlySpan<byte> data, ref int offset, int wireType)
    {
        switch (wireType)
        {
            case 0:
                return TryReadVarint(data, ref offset, out _);
            case 1:
                if (data.Length - offset < 8) return false;
                offset += 8;
                return true;
            case 2:
                if (!TryReadLength(data, ref offset, out var length)) return false;
                offset += (int)length;
                return true;
            case 3:
                while (true)
                {
                    if (!TryReadVarint(data, ref offset, out var tag)) return false;
                    var number = tag >> 3;
                    var wire = (int)(tag & 7);
                    if (number == 0) return false;
                    if (wire == 4) return true;
                    if (!TrySkipField(data, ref offset, wire)) return false;
                }
            case 5:
                if (data.Length - offset < 4) return false;
                offset += 4;
                return true;
            default:
                return false;
        }
    }
}
