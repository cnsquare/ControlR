using Avalonia.Controls.ApplicationLifetimes;
using ControlR.DesktopClient.Common.Services;
using ControlR.DesktopClient.Models;
using ControlR.Libraries.Ipc.Interfaces;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Dtos.IpcDtos;
using ControlR.Libraries.Shared.Primitives;
using Microsoft.Extensions.Logging;

namespace ControlR.DesktopClient.Services;

public class DesktopClientRpcService(
    IChatSessionManager chatSessionManager,
    IDesktopClientPermissionService desktopClientPermissionService,
    IDesktopPreviewProvider desktopPreviewService,
    IPlatformIpcMessageHandler platformMessageHandler,
    IRemoteControlHostManager remoteControlHostManager,
    IControlledApplicationLifetime appLifetime,
    ILogger<DesktopClientRpcService> logger) : IDesktopClientRpcService
{
  private readonly IControlledApplicationLifetime _appLifetime = appLifetime;
  private readonly IChatSessionManager _chatSessionManager = chatSessionManager;
  private readonly IDesktopClientPermissionService _desktopClientPermissionService = desktopClientPermissionService;
  private readonly IDesktopPreviewProvider _desktopPreviewService = desktopPreviewService;
  private readonly ILogger<DesktopClientRpcService> _logger = logger;
  private readonly IPlatformIpcMessageHandler _platformMessageHandler = platformMessageHandler;
  private readonly IRemoteControlHostManager _remoteControlHostManager = remoteControlHostManager;

  public async Task<CheckOsPermissionsResponseIpcDto> CheckOsPermissions(CheckOsPermissionsIpcDto dto)
  {
    try
    {
      _logger.LogInformation(
        "Handling OS permissions check request for {Scope}. Process ID: {ProcessId}",
        dto.Scope,
        dto.TargetProcessId);

      var permissionState = await _desktopClientPermissionService.GetPermissionState(dto.Scope);
      var response = new CheckOsPermissionsResponseIpcDto(
          permissionState.ArePermissionsGranted,
          permissionState.Reason);

      _logger.LogInformation(
        "Desktop client permission check result for {Scope}: Granted={Granted}, Reason={Reason}",
        dto.Scope,
        response.ArePermissionsGranted,
        response.Reason ?? "None");

      return response;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while checking OS permissions for {Scope}.", dto.Scope);
      return new CheckOsPermissionsResponseIpcDto(false, "Unable to determine desktop client permissions.");
    }
  }

  public async Task CloseChatSession(CloseChatSessionIpcDto dto)
  {
    try
    {
      _logger.LogInformation(
        "Handling close chat session request. Session ID: {SessionId}, Process ID: {ProcessId}",
        dto.SessionId,
        dto.TargetProcessId);

      await _chatSessionManager.CloseChatSession(dto.SessionId, true);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while handling close chat session request.");
    }
  }

  public async Task<DesktopPreviewResponseIpcDto> GetDesktopPreview(DesktopPreviewRequestIpcDto dto)
  {
    try
    {
      _logger.LogInformation(
        "Handling desktop preview request. Requester ID: {RequesterId}, Stream ID: {StreamId}, Process ID: {ProcessId}",
        dto.RequesterId,
        dto.StreamId,
        dto.TargetProcessId);

      var permissionState = await CheckOsPermissions(
          new CheckOsPermissionsIpcDto(
              dto.TargetProcessId,
              DesktopClientPermissionScope.DesktopPreview));

      if (!permissionState.ArePermissionsGranted)
      {
        _logger.LogWarning(
            "Desktop preview denied for process ID {ProcessId}. Reason: {Reason}",
            dto.TargetProcessId,
            permissionState.Reason ?? "Unknown reason");
        return new DesktopPreviewResponseIpcDto([], false, permissionState.Reason ?? "Desktop preview permission is not granted.");
      }

      var result = await _desktopPreviewService.CapturePreview();

      if (!result.IsSuccess)
      {
        _logger.LogWarning("Failed to capture preview: {Error}", result.Reason);
        return new DesktopPreviewResponseIpcDto([], false, result.Reason);
      }

      _logger.LogInformation(
        "Desktop preview captured successfully. JPEG size: {Size} bytes",
        result.Value.Length);

      return new DesktopPreviewResponseIpcDto(result.Value, true);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while handling desktop preview request.");
      return new DesktopPreviewResponseIpcDto([], false, "An error occurred while capturing desktop preview.");
    }
  }

  public Task<DesktopSessionInfoResponseIpcDto> GetDesktopSessionInfo()
  {
    return _platformMessageHandler.GetDesktopSessionInfo();
  }

  public Task InvokeCtrlAltDel(InvokeCtrlAltDelRequestDto dto)
  {
    return _platformMessageHandler.InvokeCtrlAltDel(dto);
  }

  public async Task ReceiveChatMessage(ChatMessageIpcDto dto)
  {
    try
    {
      _logger.LogInformation(
        "Handling chat message. Session ID: {SessionId}, Sender: {SenderName} ({SenderEmail})",
        dto.SessionId,
        dto.SenderName,
        dto.SenderEmail);

      await _chatSessionManager.AddMessage(dto.SessionId, dto);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while handling chat message.");
    }
  }

  public async Task<Result> ReceiveRemoteControlRequest(RemoteControlRequestIpcDto dto)
  {
    return (await StartSessionHostAsync(dto)).ToResult();
  }

  public async Task<CheckOsPermissionsResponseIpcDto> RequestRemoteControlPermission(RequestRemoteControlPermissionIpcDto dto)
  {
    try
    {
      _logger.LogInformation(
        "Handling remote control permission request for {Scope}. Process ID: {ProcessId}",
        dto.Scope,
        dto.TargetProcessId);

      var permissionState = await _desktopClientPermissionService.RequestPermission(dto.Scope);

      _logger.LogInformation(
        "Remote control permission request result for {Scope}: Granted={Granted}, Reason={Reason}",
        dto.Scope,
        permissionState.ArePermissionsGranted,
        permissionState.Reason ?? "None");

      return new CheckOsPermissionsResponseIpcDto(
          permissionState.ArePermissionsGranted,
          permissionState.Reason);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while requesting remote control permissions for {Scope}.", dto.Scope);
      return new CheckOsPermissionsResponseIpcDto(false, "Unable to request desktop client permissions.");
    }
  }

  public async Task<Result> StartSharedSessionProducer(StartSharedSessionProducerIpcDto dto)
  {
    try
    {
      if (!_remoteControlHostManager.TryGetSession(dto.RemoteControlSessionId, out var session))
      {
        // Another user-session desktop client may be hosting it; the agent asks each in turn.
        return Result.Fail("This desktop client is not hosting that remote control session.");
      }

      var producer = session.Host.Services.GetService<ISharedSessionProducer>();
      if (producer is null)
      {
        return Result.Fail("The remote control host has no shared-session producer.");
      }

      // The producer streams to the same server the host already relays to; derive its origin from the
      // session's websocket URI so no extra server configuration is needed.
      var serverBaseUri = session.RequestDto.WebsocketUri;

      _logger.LogInformation(
        "Starting shared-session producer for remote control session {RemoteControlSessionId} → shared session {SharedSessionId}.",
        dto.RemoteControlSessionId,
        dto.SharedSessionId);

      await producer.StartAsync(serverBaseUri, dto.SharedSessionId, dto.ProducerToken, CancellationToken.None);
      return Result.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while starting the shared-session producer.");
      return Result.Fail("An error occurred while starting the shared-session producer.");
    }
  }

  public async Task ShutdownDesktopClient(ShutdownCommandDto dto)
  {
    try
    {
      _logger.LogInformation("Handling shutdown command. Reason: {Reason}", dto.Reason);
      await _remoteControlHostManager.StopAllHosts(dto.Reason);

      // This handler runs on an RPC worker thread. Calling Shutdown() here makes Avalonia marshal onto
      // the UI thread via Dispatcher.Invoke and wait, but the dispatcher is already tearing down, so the
      // wait is canceled and surfaces as a TaskCanceledException on an otherwise-clean exit. Post the
      // shutdown onto the UI thread and return without waiting so it runs on the correct thread.
      Dispatcher.UIThread.Post(() => _appLifetime.Shutdown(0));
    }
    catch (OperationCanceledException ex)
    {
      // Expected: the host's lifetime token fires as part of the shutdown we just requested.
      _logger.LogInformation(ex, "Shutdown command completed during teardown.");
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while handling shutdown command.");
    }
  }

  private async Task<Result<RemoteControlSession>> StartSessionHostAsync(RemoteControlRequestIpcDto dto)
  {
    var permissionState = await CheckOsPermissions(
        new CheckOsPermissionsIpcDto(
            dto.TargetProcessId,
            DesktopClientPermissionScope.RemoteControl));

    if (!permissionState.ArePermissionsGranted)
    {
      _logger.LogWarning(
          "Remote control denied for process ID {ProcessId}. Reason: {Reason}",
          dto.TargetProcessId,
          permissionState.Reason ?? "Unknown reason");
      return Result.Fail<RemoteControlSession>(permissionState.Reason ?? "Remote control permission is not granted.");
    }

    return await _remoteControlHostManager.StartHost(dto);
  }
}
