using System.Text.Json.Serialization;

namespace Hisn.Ipc.Dtos;

public sealed record IpcEnvelope<T>(
    Guid CorrelationId,
    int ProtocolVersion,
    string CommandName,
    DateTimeOffset TimestampUtc,
    T Payload);

public static class IpcEnvelope
{
    public static IpcEnvelope<T> Create<T>(string commandName, T payload) => new(
        CorrelationId: Guid.NewGuid(),
        ProtocolVersion: 1,
        CommandName: commandName,
        TimestampUtc: DateTimeOffset.UtcNow,
        Payload: payload);
}

public sealed record IpcResponse<T>(
    Guid CorrelationId,
    bool Success,
    string? ErrorMessage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] T? Data);

public static class IpcResponse
{
    public static IpcResponse<T> Ok<T>(Guid correlationId, T data) => new(
        CorrelationId: correlationId,
        Success: true,
        ErrorMessage: null,
        Data: data);

    public static IpcResponse<T> Fail<T>(Guid correlationId, string errorMessage) => new(
        CorrelationId: correlationId,
        Success: false,
        ErrorMessage: errorMessage,
        Data: default);
}
