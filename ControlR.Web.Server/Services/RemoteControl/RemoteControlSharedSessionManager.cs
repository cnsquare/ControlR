using System.Security.Cryptography;

namespace ControlR.Web.Server.Services.RemoteControl;

/// <summary>
/// The result of starting a shared remote-control (fan-out) session. The desktop connects to the
/// fan-out endpoint as the producer with <see cref="ProducerToken"/>; each invited technician connects
/// as a viewer with <see cref="ViewerToken"/>. Tokens are secrets — never log or expose the producer
/// token to a viewer.
/// </summary>
public sealed record SharedSessionGrant(Guid SessionId, string ProducerToken, string ViewerToken);

/// <summary>
/// The device and desktop session a shared (fan-out) session targets. Stored so an authorized co-viewer
/// can chat with the person at the device without re-deriving the coordinates.
/// </summary>
public sealed record SharedSessionContext(Guid DeviceId, int SystemSessionId, int ProcessId);

/// <summary>
/// Creates and tears down shared remote-control sessions: mints the producer and viewer tokens, and
/// registers / removes them in the <see cref="IRemoteControlSharedSessionStore"/>. The fan-out itself
/// is created when the desktop producer connects and removed when it disconnects; ending a session here
/// also drops any live fan-out so viewers are disconnected.
/// </summary>
public interface IRemoteControlSharedSessionManager
{
  SharedSessionGrant StartSession(SharedSessionContext context);
  void EndSession(Guid sessionId);

  /// <summary>
  /// The device/desktop coordinates a shared session targets, or false when the session is unknown.
  /// </summary>
  bool TryGetContext(Guid sessionId, out SharedSessionContext context);

  /// <summary>
  /// The number of viewers currently connected to a shared session's fan-out, or 0 if no fan-out is
  /// live yet (the producer hasn't connected, or the session has ended).
  /// </summary>
  int GetViewerCount(Guid sessionId);
}

public sealed class RemoteControlSharedSessionManager(
  IRemoteControlSharedSessionStore store,
  IRemoteControlFanoutRegistry registry) : IRemoteControlSharedSessionManager
{
  private readonly IRemoteControlFanoutRegistry _registry = registry;
  private readonly IRemoteControlSharedSessionStore _store = store;

  public SharedSessionGrant StartSession(SharedSessionContext context)
  {
    var sessionId = Guid.NewGuid();
    var producerToken = GenerateToken();
    var viewerToken = GenerateToken();
    _store.Register(sessionId, producerToken, viewerToken, context);
    return new SharedSessionGrant(sessionId, producerToken, viewerToken);
  }

  public bool TryGetContext(Guid sessionId, out SharedSessionContext context) =>
    _store.TryGetContext(sessionId, out context);

  public void EndSession(Guid sessionId)
  {
    // Drop the live fan-out first so every viewer is disconnected, then revoke the tokens.
    _registry.Remove(sessionId);
    _store.Remove(sessionId);
  }

  public int GetViewerCount(Guid sessionId)
  {
    return _registry.TryGet(sessionId, out var fanout) ? fanout.SubscriberCount : 0;
  }

  private static string GenerateToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
