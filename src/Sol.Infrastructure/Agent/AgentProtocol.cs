using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Sol.Core.Connections;
using Sol.Core.Diagnostics;
using Sol.Core.Profiles;
using Sol.Core.Settings;
using Sol.Core.Zapret;

namespace Sol.Infrastructure.Agent;

public enum AgentOperation
{
    Status, Connect, Switch, Reconnect, Disconnect, Recover, Runtime, Probe, CheckHttps,
    TelegramConfigure, TelegramStart, TelegramStop, TelegramCheck,
    ZapretStart, ZapretStop, ZapretRecover, ZapretArguments, ZapretUpdate, ZapretClear, ZapretRestore,
    ZapretSave, ZapretCompose, ZapretCanCompose, ZapretProbe, ZapretAuto,
    GeoCached, GeoTags, GeoDomains, EngineCheck, Preferences, MigrateCatalogs, ImportGeoChunk
}
public sealed record AgentRequest(int Version, Guid Id, AgentOperation Operation, JsonElement Payload);
public sealed record AgentResponse(int Version, Guid Id, JsonElement Payload, string? Error = null);
public sealed record AgentLog(long Sequence, string Text);
public sealed record AgentStatus(ConnectionSnapshot Connection, ZapretSnapshot Zapret, bool ZapretRecovery,
    ZapretPreset[] Presets, bool TelegramRunning, int TelegramPort, string TelegramSecret, string? TelegramError,
    string[] EngineLogs, AgentLog[] Logs, Guid InstanceId, CaptureMode Capture, int MixedPort, long Revision = 0, bool Global = false);
public sealed record AgentConnect(ConnectionRequest Request, UserPreferences Preferences);
public sealed record AgentProbe(ProxyProfile[] Profiles, ServerPingMode Mode, string Url, int Timeout);
public sealed record AgentTelegramSettings(int Port, string? Secret);
public sealed record AgentGeo(bool Ip, bool Update = false);
public sealed record AgentEdit(string Id, string Text);
public sealed record AgentAuto(string[] Ids, ZapretRequest Request, ProbeScope Scope, bool Fast);
public sealed record AgentProbeScope(ProbeScope Scope, bool Fast);
public sealed record AgentCatalogMigration(Sol.Infrastructure.Zapret.OnlineCatalogSnapshot[] Catalogs, string? FlowsealCache, bool IncludeBundled, bool Complete = true);
public sealed record AgentGeoChunk(bool Ip, long Offset, long Total, string Sha256, byte[] Bytes);

public static class AgentProtocol
{
    public const int Version = 1;
    public const int MaxFrame = 16 * 1024 * 1024;
    public const string ServiceName = "SOL.Agent";
    public const string PipeName = "SOL.Agent.v1";
    public static readonly JsonSerializerOptions Json = new()
    {
        MaxDepth = 48, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { info =>
        {
            if (info.Type == typeof(UserPreferences))
            {
                foreach (var name in new[] { nameof(UserPreferences.StartInterfaceInTray), nameof(UserPreferences.RestoreVpnAfterRestart), nameof(UserPreferences.VpnWasConnected), nameof(UserPreferences.RestoreZapretAfterRestart), nameof(UserPreferences.ZapretWasRunning), nameof(UserPreferences.RestoreTelegramAfterRestart), nameof(UserPreferences.TelegramWasRunning), nameof(UserPreferences.SuspendTelegramRules) })
                {
                    var uiOnly = info.Properties.FirstOrDefault(property => property.Name == name);
                    if (uiOnly is not null) info.Properties.Remove(uiOnly);
                }
            }
        } } },
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    public static JsonElement Pack<T>(T value) => JsonSerializer.SerializeToElement(value, Json);
    public static T Unpack<T>(JsonElement element) => element.Deserialize<T>(Json) ?? throw new InvalidDataException("Пустая команда агента.");
    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (body.Length is <= 0 or > MaxFrame) throw new InvalidDataException("Превышен размер команды агента.");
        var header = new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);await stream.WriteAsync(body, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        var header = new byte[4];await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxFrame) throw new InvalidDataException("Недопустимый размер команды агента.");
        var body = new byte[length];await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(body, Json) ?? throw new InvalidDataException("Пустой ответ агента.");
    }
}
