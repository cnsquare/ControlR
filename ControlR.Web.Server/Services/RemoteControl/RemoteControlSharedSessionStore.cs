using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace ControlR.Web.Server.Services.RemoteControl;

/// <summary>
/// Access control for shared remote-control (fan-out) sessions. A session is registered with two
/// secrets: a producer token the desktop uses to publish, and a viewer token shared with the
/// technicians who may watch. The fan-out endpoint validates the presented token against the role so a
/// viewer can never connect as the producer and inject frames.
/// </summary>
public interface IRemoteControlSharedSessionStore
{
  void Register(Guid sessionId, string producerToken, string viewerToken, SharedSessionContext context);
  void Remove(Guid sessionId);
  bool ValidateProducer(Guid sessionId, string token);
  bool ValidateViewer(Guid sessionId, string token);

  /// <summary>
  /// The device/desktop coordinates a shared session targets, used to let an authorized co-viewer chat
  /// with the person at the device. Returns false when the session is unknown.
  /// </summary>
  bool TryGetContext(Guid sessionId, out SharedSessionContext context);
}

public sealed class RemoteControlSharedSessionStore : IRemoteControlSharedSessionStore
{
  private readonly ConcurrentDictionary<Guid, Entry> _sessions = new();

  public void Register(Guid sessionId, string producerToken, string viewerToken, SharedSessionContext context)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(producerToken);
    ArgumentException.ThrowIfNullOrWhiteSpace(viewerToken);
    _sessions[sessionId] = new Entry(Hash(producerToken), Hash(viewerToken), context);
  }

  public void Remove(Guid sessionId) => _sessions.TryRemove(sessionId, out _);

  public bool ValidateProducer(Guid sessionId, string token) =>
    _sessions.TryGetValue(sessionId, out var entry) && FixedTimeEquals(entry.ProducerHash, token);

  public bool ValidateViewer(Guid sessionId, string token) =>
    _sessions.TryGetValue(sessionId, out var entry) && FixedTimeEquals(entry.ViewerHash, token);

  public bool TryGetContext(Guid sessionId, out SharedSessionContext context)
  {
    if (_sessions.TryGetValue(sessionId, out var entry))
    {
      context = entry.Context;
      return true;
    }

    context = default!;
    return false;
  }

  private static bool FixedTimeEquals(byte[] expectedHash, string presented) =>
    !string.IsNullOrEmpty(presented) &&
    CryptographicOperations.FixedTimeEquals(expectedHash, Hash(presented));

  private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

  private sealed record Entry(byte[] ProducerHash, byte[] ViewerHash, SharedSessionContext Context);
}
