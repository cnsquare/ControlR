using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Claims;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Web.Server.Authz.Permissions;
using ControlR.Web.Server.Services.RemoteControl;
using ControlR.Web.Server.Services.RemoteSessions;
using Microsoft.AspNetCore.SignalR;

namespace ControlR.Web.Server.Hubs;

public partial class ViewerHub
{
  private static readonly string[] _remoteControlPermissionNames =
  [
    PermissionNames.DeviceClipboardRead,
    PermissionNames.DeviceClipboardWrite,
    PermissionNames.DeviceRemoteControlAudio,
    PermissionNames.DeviceRemoteControlBlockInput,
    PermissionNames.DeviceRemoteControlConnect,
    PermissionNames.DeviceRemoteControlInteract,
    PermissionNames.DeviceRemoteControlPrivacyScreen,
    PermissionNames.DeviceRemoteControlRecord
  ];

  // Commands arrive at input rate, so the device's permissions are resolved once and reused.
  // The cache is keyed by device alone because every evaluation input is fixed for the connection.
  // A session discriminator would only add entries holding an identical answer.
  private ConcurrentDictionary<Guid, IReadOnlySet<string>> RemoteControlAuthorizations
  {
    get
    {
      lock (Context.Items)
      {
        if (GetItem<ConcurrentDictionary<Guid, IReadOnlySet<string>>?>(null) is { } cached)
        {
          return cached;
        }

        var created = new ConcurrentDictionary<Guid, IReadOnlySet<string>>();
        SetItem(created);
        return created;
      }
    }
  }

  // Shared (fan-out) session ids this connection started. A shared session is owned by the inviting
  // technician's connection: when that connection drops, these are ended so neither the fan-out nor the
  // grant tokens outlive the session that owns them. (Keyed by caller-member name, so it does not
  // collide with the other Context.Items-backed collections on this hub.)
  private ConcurrentDictionary<Guid, byte> StartedSharedSessions
  {
    get
    {
      lock (Context.Items)
      {
        if (GetItem<ConcurrentDictionary<Guid, byte>?>(null) is { } existing)
        {
          return existing;
        }

        var created = new ConcurrentDictionary<Guid, byte>();
        SetItem(created);
        return created;
      }
    }
  }

  public async Task<HubResult<ActiveDesktopSessionsResponseDto>> GetActiveDesktopSessions2(GetActiveDesktopSessionsRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.RemoteControlConnect) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail<ActiveDesktopSessionsResponseDto>("Unauthorized.");
      }

      var device = authResult.Value;
      var principal = Context.User?.ToPrincipalDescriptor();
      if (principal is null)
      {
        return HubResult.Fail<ActiveDesktopSessionsResponseDto>("Unauthorized.");
      }

      var sessions = await _agentHub.Clients.Client(device.ConnectionId).GetActiveDesktopSessions();
      var authorizedSessions = sessions.Where(x => _desktopSessionAccessAuthorizer
        .CanUse(principal, request.DeviceId, x.SystemSessionId))
        .ToImmutableList();

      return HubResult.Ok(new ActiveDesktopSessionsResponseDto(authorizedSessions));
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting Windows sessions from agent.");
      return HubResult.Fail<ActiveDesktopSessionsResponseDto>("An error occurred.");
    }
  }

  public async Task<HubResult> InvokeCtrlAltDel2(InvokeCtrlAltDelViewerRequestDto request)
  {
    try
    {
      _logger.LogInformation(
        "Invoking CtrlAltDel for device {DeviceId} and process {ProcessId}.  User: {UserId}",
        request.DeviceId,
        request.TargetDesktopProcessId,
        Context.UserIdentifier);

      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.CtrlAltDelSend) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      if (!TryGetUserId(out var userId))
      {
        _logger.LogError("Failed to get user ID for CtrlAltDel invocation.");
        return HubResult.Fail("Failed to get user ID.");
      }

      var displayNameResult = await GetDisplayName(userId);
      if (!displayNameResult.IsSuccess)
      {
        return HubResult.Fail(displayNameResult.Reason ?? "Failed to resolve display name.");
      }

      var dto = new InvokeCtrlAltDelRequestDto(
        request.TargetDesktopProcessId,
        Context.User?.Identity?.Name ?? "Unknown",
        request.DesktopSessionType);

      return await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .InvokeCtrlAltDel(dto);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "An error occurred while invoking CtrlAltDel.");
      return HubResult.Fail("An error occurred while invoking CtrlAltDel.");
    }
  }

  public async Task<HubResult> RequestRemoteControlPermission2(RequestRemoteControlPermissionRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.RemoteControlConnect) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail("Unauthorized.");
      }

      return await _agentHub.Clients
        .Client(authResult.Value.ConnectionId)
        .RequestRemoteControlPermission(request.TargetProcessId);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while requesting remote control permission.");
      return HubResult.Fail("An error occurred while requesting remote control permission.");
    }
  }

  public Task<HubResult> RequestRemoteControlSession3(RemoteControlSessionRequestDto sessionRequestDto)
  {
    return RequestRemoteControlSessionCore(sessionRequestDto);
  }

  /// <summary>
  /// Starts a shared (fan-out) remote-control session for a device the caller may control, and returns
  /// the viewer token the caller shares with invited technicians. The producer token is never returned
  /// here — it is delivered to the device over the agent/IPC channel (IAgentHubClient.StartSharedSessionProducer),
  /// which connects to the fan-out endpoint as the single producer. If the device cannot start producing,
  /// the grant is torn down so no viewer waits on a stream that never comes.
  /// </summary>
  public async Task<HubResult<StartSharedSessionResponseDto>> StartSharedRemoteControlSession(StartSharedSessionRequestDto request)
  {
    try
    {
      if (await TryAuthorizeAgainstDevice(request.DeviceId, DeviceResourcePolicies.RemoteControlConnect) is not { IsSuccess: true } authResult)
      {
        return HubResult.Fail<StartSharedSessionResponseDto>("Unauthorized.");
      }

      var device = authResult.Value;
      if (!device.IsOnline || string.IsNullOrWhiteSpace(device.ConnectionId))
      {
        return HubResult.Fail<StartSharedSessionResponseDto>("Device is not currently online.", OperationFailureCode.DeviceOffline);
      }

      var grant = _sharedSessionManager.StartSession(
        new SharedSessionContext(request.DeviceId, request.TargetSystemSession, request.TargetProcessId));

      // Tell the device to tee its active remote-control session to the fan-out as the producer. If it
      // can't (host gone, offline), tear the grant down so no viewer waits on a stream that never comes.
      HubResult producerResult;
      try
      {
        producerResult = await _agentHub.Clients
          .Client(device.ConnectionId)
          .StartSharedSessionProducer(new StartSharedSessionProducerDto(
            request.RemoteControlSessionId,
            grant.SessionId,
            grant.ProducerToken));
      }
      catch (Exception ex)
      {
        _sharedSessionManager.EndSession(grant.SessionId);
        _logger.LogError(ex, "The agent could not be reached to start the shared-session producer.");
        return HubResult.Fail<StartSharedSessionResponseDto>("The device could not start sharing.");
      }

      if (!producerResult.IsSuccess)
      {
        _sharedSessionManager.EndSession(grant.SessionId);
        return HubResult.Fail<StartSharedSessionResponseDto>(
          producerResult.Reason ?? "The device could not start sharing.");
      }

      // This connection owns the session; ending it is tied to the connection's lifetime (OnDisconnected).
      StartedSharedSessions[grant.SessionId] = 0;

      _logger.LogInformation(
        "Shared remote-control session {SessionId} started for device {DeviceId} by {UserId}.",
        grant.SessionId,
        request.DeviceId,
        Context.UserIdentifier);

      // The caller (inviting technician) gets only the viewer token; the producer token stays secret.
      return HubResult.Ok(new StartSharedSessionResponseDto(grant.SessionId, grant.ViewerToken));
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while starting a shared remote-control session.");
      return HubResult.Fail<StartSharedSessionResponseDto>("An error occurred.");
    }
  }

  /// <summary>
  /// Ends a shared (fan-out) session, dropping the fan-out and revoking its tokens so every invited
  /// viewer is disconnected.
  /// </summary>
  public async Task<HubResult> EndSharedRemoteControlSession(EndSharedSessionRequestDto request)
  {
    try
    {
      // Only someone authorized for the shared session's device may end it. The session id alone is a
      // secret capability; we additionally require an authenticated viewer connection.
      if (!TryGetUserId(out _))
      {
        return HubResult.Fail("Unauthorized.");
      }

      _sharedSessionManager.EndSession(request.SessionId);
      StartedSharedSessions.TryRemove(request.SessionId, out _);
      _logger.LogInformation(
        "Shared remote-control session {SessionId} ended by {UserId}.",
        request.SessionId,
        Context.UserIdentifier);
      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while ending a shared remote-control session.");
      return HubResult.Fail("An error occurred.");
    }
  }

  /// <summary>
  /// Returns how many invited technicians are currently watching a shared session. Only the connection
  /// that started the session may ask — the session id is a capability, so we scope the answer to the
  /// owner rather than anyone who holds the id.
  /// </summary>
  public Task<HubResult<int>> GetSharedSessionViewerCount(SharedSessionViewerCountRequestDto request)
  {
    try
    {
      if (!StartedSharedSessions.ContainsKey(request.SessionId))
      {
        return Task.FromResult(HubResult.Fail<int>("Unauthorized."));
      }

      var count = _sharedSessionManager.GetViewerCount(request.SessionId);
      return Task.FromResult(HubResult.Ok(count));
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting the shared-session viewer count.");
      return Task.FromResult(HubResult.Fail<int>("An error occurred."));
    }
  }

  /// <summary>
  /// Returns the device/desktop coordinates a shared session targets so an invited co-viewer can chat
  /// with the person at the device. Unlike the viewer-count check (owner only), any caller may ask, but
  /// only one authorized to chat on the session's device gets the coordinates; everyone else is refused.
  /// The coordinates are not a secret, but gating them on the chat permission keeps the co-view page from
  /// offering a chat the caller could never actually send.
  /// </summary>
  public async Task<HubResult<SharedSessionChatContextDto>> GetSharedSessionChatContext(
    GetSharedSessionChatContextRequestDto request)
  {
    try
    {
      if (!_sharedSessionManager.TryGetContext(request.SessionId, out var context))
      {
        return HubResult.Fail<SharedSessionChatContextDto>("Shared session not found.");
      }

      if (await TryAuthorizeAgainstDevice(context.DeviceId, DeviceResourcePolicies.ChatSend) is not { IsSuccess: true })
      {
        return HubResult.Fail<SharedSessionChatContextDto>("Unauthorized.");
      }

      return HubResult.Ok(
        new SharedSessionChatContextDto(context.DeviceId, context.SystemSessionId, context.ProcessId));
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while getting the shared-session chat context.");
      return HubResult.Fail<SharedSessionChatContextDto>("An error occurred.");
    }
  }

  private async Task<HubResult> RequestRemoteControlSessionCore(RemoteControlSessionRequestDto sessionRequestDto)
  {
    try
    {
      if (!TryGetUserId(out var userId))
      {
        return HubResult.Fail("Failed to get user ID.");
      }

      var remoteIp = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString();

      var displayNameResult = await GetDisplayName(userId);
      if (!displayNameResult.IsSuccess)
      {
        return HubResult.Fail(displayNameResult.Reason ?? "Failed to resolve display name.");
      }

      var displayName = displayNameResult.Value;

      _logger.LogInformation(
        "Starting streaming session requested by user {DisplayName} ({UserId}) for device {DeviceId} from IP {RemoteIp}.",
        displayName,
        userId,
        sessionRequestDto.DeviceId,
        remoteIp);

      if (!CanUseDesktopSession(sessionRequestDto.DeviceId, sessionRequestDto.TargetSystemSession))
      {
        return HubResult.Fail("The requested desktop session is not authorized.");
      }

      var device = await _appDb.Devices
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == sessionRequestDto.DeviceId, Context.ConnectionAborted);

      if (device is null)
      {
        _logger.LogWarning("Device {DeviceId} not found.", sessionRequestDto.DeviceId);
        return HubResult.Fail("Device not found.");
      }

      if (Context.User is not { } user)
      {
        return HubResult.Fail("Unauthorized.");
      }

      var allowedPermissions = await TryGetRemoteControlPermissions(
        device,
        user,
        Context.ConnectionAborted);

      if (allowedPermissions is null ||
          !allowedPermissions.Contains(PermissionNames.DeviceRemoteControlConnect))
      {
        _logger.LogCritical(
          "Unauthorized remote control session attempted by user: {UserName}.  Device: {DeviceId}.",
          Context.UserIdentifier,
          sessionRequestDto.DeviceId);
        return HubResult.Fail("Unauthorized.");
      }

      if (!device.IsOnline || string.IsNullOrWhiteSpace(device.ConnectionId))
      {
        _logger.LogWarning("Device {DeviceId} is not online.", sessionRequestDto.DeviceId);
        return HubResult.Fail("Device is not currently online.", OperationFailureCode.DeviceOffline);
      }

      var notifyUser = await _effectiveUserPreferencesResolver.GetNotifyUserOnSessionStart(
        device.TenantId,
        userId,
        Context.ConnectionAborted);

      sessionRequestDto = sessionRequestDto with
      {
        // Viewer commands reach the desktop client over the relay unchecked, so this is the
        // one point where audio is decided. It replaces whatever the viewer sent.
        AllowAudio = !_appOptions.CurrentValue.DisableRemoteAudio &&
          allowedPermissions.Contains(PermissionNames.DeviceRemoteControlAudio),
        AllowedPermissions =
        [
          .. allowedPermissions.Where(x =>
            x != PermissionNames.DeviceRemoteControlRecord ||
            !_appOptions.CurrentValue.DisableSessionRecording)
        ],
        NotifyUserOnSessionStart = notifyUser,
        VideoEncoder = Enum.IsDefined(sessionRequestDto.VideoEncoder)
          ? sessionRequestDto.VideoEncoder
          : CaptureEncoderType.Image,
        ViewerConnectionId = Context.ConnectionId,
        ViewerName = displayName
      };

      var result = await StartLoggedSession(
        new RemoteSessionStart(
          sessionRequestDto.SessionId,
          device.TenantId,
          device.Id,
          device.Name,
          userId,
          displayName,
          remoteIp),
        () => _agentHub.Clients
          .Client(device.ConnectionId)
          .CreateRemoteControlSession(sessionRequestDto));

      if (!result.IsSuccess)
      {
        return HubResult.Fail(
          result.Reason ?? "The agent failed to start the remote control session.",
          result.FailureCode);
      }

      return HubResult.Ok();
    }
    catch (Exception ex)
    {
      const string reason = "An error occurred while requesting the remote control session.";
      _logger.LogError(ex, reason);
      return HubResult.Fail(reason);
    }
  }

  /// <summary>
  /// Writes the log before the agent hears about the session, so a failed write stops the
  /// session instead of letting one run with no record.
  /// </summary>
  private async Task<HubResult> StartLoggedSession(RemoteSessionStart start, Func<Task<HubResult>> startOnAgent)
  {
    await _remoteSessionLogger.LogStarted(start, Context.ConnectionAborted);

    HubResult result;
    try
    {
      result = await startOnAgent();
    }
    catch (Exception)
    {
      await _remoteSessionLogger.LogFailed(start.SessionId, "The agent could not be reached.");
      throw;
    }

    if (result is not { IsSuccess: true })
    {
      await _remoteSessionLogger.LogFailed(start.SessionId, result?.Reason ?? "The agent refused the session.");
    }

    return result!;
  }

  private async Task<IReadOnlySet<string>?> TryGetRemoteControlPermissions(
    Device device,
    ClaimsPrincipal user,
    CancellationToken cancellationToken)
  {
    var cache = RemoteControlAuthorizations;
    if (cache.TryGetValue(device.Id, out var cached))
    {
      return cached;
    }

    if (user.ToPrincipalDescriptor() is not { } principal)
    {
      return null;
    }

    var resource = await _resourceFactory.CreateDevice(device, cancellationToken);
    var decisions = await _permissionEvaluator.EvaluateMany(
      principal,
      _remoteControlPermissionNames,
      resource,
      cancellationToken);

    var allowedPermissions = decisions
      .Where(x => x.Value.Allowed)
      .Select(x => x.Key)
      .ToHashSet(StringComparer.Ordinal);

    if (device.IsOnline && !string.IsNullOrWhiteSpace(device.ConnectionId))
    {
      await _deviceConnectionRegistry.Set(device.Id, device.ConnectionId, cancellationToken);
    }

    return cache.GetOrAdd(device.Id, allowedPermissions);
  }
}
