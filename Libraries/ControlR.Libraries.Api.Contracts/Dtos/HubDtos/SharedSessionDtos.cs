namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// Asks the server to start a shared (fan-out) remote-control session for a device the caller is
/// already authorized to control, so additional invited technicians can watch the same stream.
/// <paramref name="RemoteControlSessionId"/> is the caller's own active remote-control session: the
/// device tees that session's already-encoded frames to the fan-out.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record StartSharedSessionRequestDto(
  Guid DeviceId,
  Guid RemoteControlSessionId,
  int TargetSystemSession = 0,
  int TargetProcessId = 0);

/// <summary>
/// Server → agent → device instruction to begin producing to a shared (fan-out) session. The device
/// finds the running host for <paramref name="RemoteControlSessionId"/> and connects to the fan-out
/// endpoint as the producer for <paramref name="SharedSessionId"/> using <paramref name="ProducerToken"/>.
/// The producer token is a secret and is never sent to any viewer.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record StartSharedSessionProducerDto(Guid RemoteControlSessionId, Guid SharedSessionId, string ProducerToken);

/// <summary>
/// The viewer-facing result of starting a shared session. The inviting technician shares the
/// <see cref="SessionId"/> and <see cref="ViewerToken"/> with invited technicians, who connect to the
/// fan-out endpoint as viewers. The producer token is never returned to any viewer — it is delivered
/// only to the device that produces the stream.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record StartSharedSessionResponseDto(Guid SessionId, string ViewerToken);

/// <summary>
/// Ends a shared (fan-out) remote-control session, disconnecting all invited viewers.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record EndSharedSessionRequestDto(Guid SessionId);

/// <summary>
/// Asks how many invited technicians are currently watching a shared (fan-out) session the caller owns.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record SharedSessionViewerCountRequestDto(Guid SessionId);

/// <summary>
/// A co-viewer asks for the device/desktop coordinates of a shared session so it can chat with the
/// person at the device. The server returns them only to a caller authorized to chat on that device.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record GetSharedSessionChatContextRequestDto(Guid SessionId);

/// <summary>
/// The device/desktop coordinates a co-viewer needs to send chat for a shared session. The caller still
/// has to hold the chat permission; this only names which device and desktop session the chat targets.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record SharedSessionChatContextDto(Guid DeviceId, int SystemSessionId, int ProcessId);
