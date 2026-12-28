using System.Net;
using System.Text.Json;

namespace ShiroBot.Plugin.AppIdQuery;

internal readonly record struct VersionResult(bool Found, string? Version);

internal static class VersionLookup
{
    private const int MaxBodyBytes = 4 * 1024 * 1024;
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ShiroBot-AppIdQuery");
        return client;
    }

    internal static async Task<VersionResult> LookupAsync(string baseUrl, int timeoutSeconds, uint subId,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("版本查询地址无效");

        var url = baseUrl.Contains('?')
            ? $"{baseUrl}&subid={subId.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
            : $"{baseUrl}?subid={subId.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 30)));

        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound) return new VersionResult(false, null);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"版本接口返回 HTTP {(int)response.StatusCode}");

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes) throw new InvalidDataException("版本接口响应过大");
            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        using var document = await JsonDocument.ParseAsync(buffer, cancellationToken: timeout.Token)
            .ConfigureAwait(false);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("版本接口响应格式错误");

        var code = root.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.Number
            ? codeElement.GetInt32()
            : -1;
        if (code == 404) return new VersionResult(false, null);
        if (code != 200) throw new InvalidDataException("版本接口暂不可用");

        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("版本接口暂不可用");

        if (data.TryGetProperty("sub_appid", out var idElement))
        {
            var remoteId = idElement.ValueKind == JsonValueKind.Number
                ? idElement.GetUInt64()
                : ulong.TryParse(idElement.GetString(), out var parsed) ? parsed : 0;
            if (remoteId != subId) throw new InvalidDataException("版本接口返回的 AppID 不匹配");
        }

        if (!data.TryGetProperty("ver", out var verElement) || verElement.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("版本接口暂不可用");

        var version = verElement.GetString();
        if (string.IsNullOrWhiteSpace(version)) throw new InvalidDataException("版本接口暂不可用");
        return new VersionResult(true, version.Trim());
    }
}
