namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.Internal;

public record UpdateDeviceAgentNameRequestDto(Guid DeviceId, string? AgentDisplayName);
