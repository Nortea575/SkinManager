using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkinManager.Runtime;

internal enum AgentOperation
{
    Apply,
    Remove,
    Stop,
    GetStatus,
    ConfigureCompatibility,
    SetVideoVolume,
    ApplyWithMedia
}

internal readonly record struct AgentMediaPart(string Key, int Length);

internal sealed class AgentCommand
{
    public Guid RequestId { get; init; }
    public AgentOperation Operation { get; init; }
    public RuntimeApplyRequest? ApplyRequest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AgentMediaPart[]? MediaParts { get; init; }
    public RuntimeCompatibilityRequest? CompatibilityRequest { get; init; }
    public int? VideoVolume { get; init; }
}

internal sealed class AgentResponse
{
    public Guid RequestId { get; init; }
    public RuntimeStatusState State { get; init; }
    public string? SkinId { get; init; }
    public string? Endpoint { get; init; }
    public string? Message { get; init; }
    public bool? IsDebugPortOpen { get; init; }
    public int AppliedTargetCount { get; init; }
    public double? UserTransparency { get; init; }
    public CodexProcessIdentity? ConnectedInstance { get; init; }
    public RuntimeCompatibilityResult? CompatibilityResult { get; init; }

    public RuntimeStatus ToStatus() => new(State, SkinId, Endpoint, Message, IsDebugPortOpen, AppliedTargetCount,
        ConnectedInstance, CompatibilityResult, UserTransparency);

    public static AgentResponse From(Guid requestId, RuntimeStatus status) => new()
    {
        RequestId = requestId,
        State = status.State,
        SkinId = status.SkinId,
        Endpoint = status.Endpoint,
        Message = status.Message,
        IsDebugPortOpen = status.IsDebugPortOpen,
        AppliedTargetCount = status.AppliedTargetCount,
        UserTransparency = status.UserTransparency,
        ConnectedInstance = status.ConnectedInstance,
        CompatibilityResult = status.CompatibilityResult
    };

    public static AgentResponse From(Guid requestId, RuntimeStatus status, RuntimeCompatibilityResult compatibilityResult) => new()
    {
        RequestId = requestId,
        State = status.State,
        SkinId = status.SkinId,
        Endpoint = status.Endpoint,
        Message = status.Message,
        IsDebugPortOpen = status.IsDebugPortOpen,
        AppliedTargetCount = status.AppliedTargetCount,
        UserTransparency = status.UserTransparency,
        ConnectedInstance = status.ConnectedInstance,
        CompatibilityResult = compatibilityResult
    };
}

internal static class AgentPipeProtocol
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    internal static string MediaReady(Guid requestId) => $"READY {requestId:N}";

    internal static async Task<AgentCommand?> ReadCommandAsync(Stream pipe, StreamWriter writer, CancellationToken cancellationToken)
    {
        var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(line))
            return null;

        var command = JsonSerializer.Deserialize<AgentCommand>(line, JsonOptions);
        if (command is null || command.RequestId == Guid.Empty)
            return null;
        if (command.Operation != AgentOperation.ApplyWithMedia)
            return command.MediaParts is null ? command : null;
        if (command.ApplyRequest is null || command.MediaParts is not { Length: > 0 and <= SkinPackageReader.MaxFiles } parts)
            return null;

        var keys = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        foreach (var (key, length) in parts)
        {
            if (key is null || key.Length < 64 || key.AsSpan()[..^64] is not ("sha256-" or "audio-") ||
                key.AsSpan(^64).ContainsAnyExcept("0123456789abcdef") || !keys.Add(key) ||
                length <= 0 || length > SkinPackageReader.MaxSingleFileBytes)
                return null;
            total += length;
            if (total > SkinPackageReader.MaxExpandedBytes)
                return null;
        }

        // The sender waits for this line so the text reader cannot buffer any binary bytes.
        await writer.WriteLineAsync(MediaReady(command.RequestId).AsMemory(), cancellationToken).ConfigureAwait(false);
        var media = new Dictionary<string, byte[]>(parts.Length, StringComparer.Ordinal);
        foreach (var (key, length) in parts)
        {
            var bytes = new byte[length];
            await pipe.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            media.Add(key, bytes);
        }
        return new AgentCommand
        {
            RequestId = command.RequestId,
            Operation = AgentOperation.Apply,
            ApplyRequest = command.ApplyRequest with { Media = media }
        };
    }

    public static string GetPipeName(string agentExecutablePath)
    {
        var identity = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        var normalizedAgentPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(agentExecutablePath)).ToUpperInvariant();
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(identity + "\n" + normalizedAgentPath));
        return "SkinManager.Agent." + Convert.ToHexString(digest.AsSpan(0, 10));
    }
}
