namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;

public record UpdateDeviceAgentNameRequestDto(Guid DeviceId, string? AgentDisplayName);
