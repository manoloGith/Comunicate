using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MobileBridge.Core;

/// <summary>Protocolo v1. Ver docs/protocol/v1.md.</summary>
public static class Protocol
{
    public const int Version = 1;
    public const int DefaultTcpPort = 47100;
    public const int DefaultUdpDiscoveryPort = 47101;
    public const int MaxFrameBytes = 64 * 1024;
    public const string DiscoveryProbe = "MBDISCOVER1";
    public const string DnsSdService = "_mobilebridge._tcp.local";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = false,
    };

    public static JsonObject Body<T>(T value) => (JsonObject)JsonSerializer.SerializeToNode(value, Json)!;

    public static T Parse<T>(JsonObject? body)
    {
        try { return (body ?? new JsonObject()).Deserialize<T>(Json) ?? throw new ProtocolException(ErrorCode.BadMessage, "null body"); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        { throw new ProtocolException(ErrorCode.BadMessage, "invalid body"); }
    }
}

public static class MsgType
{
    public const string Hello = "hello", HelloAck = "hello_ack", Ping = "ping", Pong = "pong", Bye = "bye", Error = "error",
        PairRequest = "pair_request", PairChallenge = "pair_challenge", PairReveal = "pair_reveal", PairConfirm = "pair_confirm",
        PairResult = "pair_result", Unpair = "unpair", Revoked = "revoked", Perms = "perms";
}

public static class ErrorCode
{
    public const string BadFrame = "bad_frame", BadMessage = "bad_message", BadSequence = "bad_sequence", UnsupportedVersion = "unsupported_version",
        NotReady = "not_ready", NotPaired = "not_paired", Forbidden = "forbidden", UnknownType = "unknown_type", Busy = "busy",
        RateLimited = "rate_limited", NotFound = "not_found", Internal = "internal";
}

/// <summary>Permisos/funciones. Mismos identificadores que en Kotlin (Perm).</summary>
public static class Perm
{
    public const string Echo = "echo", Files = "files", Clipboard = "clipboard", Share = "share", Notifications = "notifications",
        Battery = "battery", Media = "media", Input = "input", Commands = "commands", Browse = "browse", Ring = "ring";
    public static readonly string[] All = { Echo, Files, Clipboard, Share, Notifications, Battery, Media, Input, Commands, Browse, Ring };
    public static readonly HashSet<string> Sensitive = new() { Input, Commands, Browse };
    public static HashSet<string> Default => All.Where(p => !Sensitive.Contains(p)).ToHashSet();
}

/// <summary>Sobre común {"v","type","id","re","body"}.</summary>
public sealed record Message
{
    [JsonPropertyName("v")] public int V { get; init; } = Protocol.Version;
    public required string Type { get; init; }
    public long Id { get; init; }
    public long? Re { get; init; }
    public JsonObject Body { get; init; } = new();

    public byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(this, Protocol.Json);
    public T BodyAs<T>() => Protocol.Parse<T>(Body);
    public string? Str(string key) => Body.TryGetPropertyValue(key, out var n) && n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static Message Decode(ReadOnlySpan<byte> utf8)
    {
        Message? m;
        try { m = JsonSerializer.Deserialize<Message>(utf8, Protocol.Json); }
        catch (JsonException) { throw new ProtocolException(ErrorCode.BadMessage, "unparseable message"); }
        if (m is null) throw new ProtocolException(ErrorCode.BadMessage, "null message");
        if (m.V != Protocol.Version) throw new ProtocolException(ErrorCode.UnsupportedVersion, $"v={m.V}");
        if (m.Id < 1) throw new ProtocolException(ErrorCode.BadMessage, "id must be >= 1");
        if (m.Type.Length is 0 or > 32 || !m.Type.All(c => c is >= 'a' and <= 'z' or '_')) throw new ProtocolException(ErrorCode.BadMessage, "invalid type");
        return m;
    }
}

public sealed class ProtocolException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed record DataChannelRequest(string Tid, int Index, long Offset, string Dir);
public sealed record HelloBody(string Name, string Platform, int ProtoMin, int ProtoMax, string Role = "control",
    int? HeartbeatSec = null, List<string>? Grants = null, DataChannelRequest? Data = null);
public sealed record HelloAckBody(string Name, string Platform, int Proto, int HeartbeatSec, int IdleTimeoutSec, bool Paired,
    List<string>? Grants = null, string Profile = "immediate");
public sealed record ErrorBody(string Code, string? Message = null);
public sealed record PingBody(long Ts);
public sealed record PairRequestBody(string Commit);
public sealed record PairChallengeBody(string Nonce);
public sealed record PairRevealBody(string Nonce);
public sealed record PairConfirmBody(bool Accept);
public sealed record PairResultBody(bool Ok, string? Reason = null, List<string>? Grants = null);
public sealed record PermsBody(List<string> Grants);
