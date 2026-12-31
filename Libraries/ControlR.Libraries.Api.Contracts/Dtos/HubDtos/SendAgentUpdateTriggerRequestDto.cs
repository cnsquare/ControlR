namespace ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

/// <summary>
/// Triggers an agent update check. <paramref name="Reinstall"/> forces the agent to reinstall the
/// current bundle even when its hash already matches the server's — a repair, versus the normal check
/// that skips when the installed bundle is identical.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record SendAgentUpdateTriggerRequestDto(Guid DeviceId, bool Reinstall = false);
