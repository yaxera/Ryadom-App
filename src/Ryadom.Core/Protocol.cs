using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ryadom.Core;

internal static class Wire
{
    public const int Version = 1;
    public const int MaxOfferBytes = 32 * 1024 * 1024;
    public const int MaxControlBytes = 4 * 1024 * 1024;
    public const int MaxFiles = 20_000;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static async Task WriteAsync<T>(Stream stream, T message, CancellationToken token)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, 4), payload.Length);
        payload.CopyTo(frame, 4);
        await stream.WriteAsync(frame, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public static async Task<JsonDocument> ReadAsync(Stream stream, int maxBytes, CancellationToken token)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (length <= 0 || length > maxBytes)
        {
            throw new InvalidDataException("Некорректный размер служебного сообщения.");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, token).ConfigureAwait(false);
        return JsonDocument.Parse(payload);
    }

    public static string? MessageType(JsonElement element) =>
        element.TryGetProperty("type", out var value) ? value.GetString() : null;

    public static string? OptionalString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

internal sealed class OfferFrame
{
    public string Type { get; set; } = "offer";
    public string App { get; set; } = "ryadom";
    public int Protocol { get; set; } = Wire.Version;
    public string TransferId { get; set; } = "";
    public string SenderId { get; set; } = "";
    public string SenderName { get; set; } = "";
    public string SenderPublicKey { get; set; } = "";
    public List<TransferFile> Files { get; set; } = new();
    public long TotalSize { get; set; }
    public string Signature { get; set; } = "";
}

internal sealed class FinishFrame
{
    public string Type { get; set; } = "finish";
    public List<string> Hashes { get; set; } = new();
}

internal sealed class HelloFrame
{
    public string App { get; set; } = "ryadom";
    public int V { get; set; } = Wire.Version;
    public string Kind { get; set; } = "hello";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public int TcpPort { get; set; }
    public string DeviceType { get; set; } = "desktop";
    public string AppVersion { get; set; } = "";
    public bool ClipboardAvailable { get; set; }
    public int CastPort { get; set; }
}

internal sealed class ClipboardRequestFrame
{
    public string Type { get; set; } = "clipboard-get";
    public string App { get; set; } = "ryadom";
    public int Protocol { get; set; } = Wire.Version;
    public string RequestId { get; set; } = "";
    public string RequesterId { get; set; } = "";
    public string RequesterName { get; set; } = "";
    public string RequesterPublicKey { get; set; } = "";
    public string Signature { get; set; } = "";
}
