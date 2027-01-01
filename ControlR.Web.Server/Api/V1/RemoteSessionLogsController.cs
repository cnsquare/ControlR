using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;

namespace ControlR.Web.Server.Api.V1;

/// <summary>
/// The history of remote sessions and file operations. Listing is a read of the audit trail; individual
/// entries can only be removed by a caller holding the dedicated, high-privilege delete permission, which
/// is kept separate from the read permission so that reading the trail never implies editing it.
/// </summary>
[Route(HttpConstants.V1.RemoteSessionLogsEndpoint)]
[ApiController]
[Authorize]
[ApiVersion(ApiVersions.V1)]
public class RemoteSessionLogsController(AppDb appDb) : ControllerBase
{
  private const int DefaultTake = 200;
  private const int MaxTake = 1000;

  private readonly AppDb _appDb = appDb;

  /// <summary>
  /// Lists sessions, most recent first.
  /// </summary>
  [HttpGet]
  [Authorize(Policy = PolicyNames.RequireAuthorizationLogsRead)]
  [ProducesResponseType(typeof(V1Dtos.RemoteSessionLogDto[]), StatusCodes.Status200OK)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  public async Task<ActionResult<V1Dtos.RemoteSessionLogDto[]>> GetRemoteSessionLogs(
    [FromQuery] Guid tenantId,
    [FromQuery] Guid? deviceId,
    [FromQuery] int take,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var query = _appDb.RemoteSessionLogs
      .AsNoTracking()
      .Where(x => x.TenantId == resolvedTenantId);

    if (deviceId is not null)
    {
      query = query.Where(x => x.DeviceId == deviceId);
    }

    var limit = take <= 0 ? DefaultTake : Math.Min(take, MaxTake);

    var logs = await query
      .OrderByDescending(x => x.StartedAt)
      .Take(limit)
      .Select(x => new V1Dtos.RemoteSessionLogDto(
        x.Id,
        x.SessionId,
        x.DeviceId,
        x.DeviceName,
        x.UserId,
        x.UserName,
        x.IpAddress,
        x.StartedAt,
        x.EndedAt,
        x.FailureReason,
        x.WasInterrupted,
        x.Kind,
        x.Detail))
      .ToArrayAsync(cancellationToken);

    return Ok(logs);
  }

  /// <summary>
  /// Deletes a single remote session log entry.
  /// </summary>
  [HttpDelete("{id:guid}")]
  [Authorize(Policy = PolicyNames.RequireRemoteSessionLogsDelete)]
  [ProducesResponseType(StatusCodes.Status204NoContent)]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
  [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
  public async Task<IActionResult> DeleteRemoteSessionLog(
    [FromRoute] Guid id,
    [FromQuery] Guid tenantId,
    CancellationToken cancellationToken)
  {
    if (!User.TryResolveTenantId(tenantId, out var resolvedTenantId))
    {
      return Forbid();
    }

    var log = await _appDb.RemoteSessionLogs
      .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == resolvedTenantId, cancellationToken);

    if (log is null)
    {
      return Problem(detail: "Session log not found.", statusCode: StatusCodes.Status404NotFound);
    }

    _appDb.RemoteSessionLogs.Remove(log);
    await _appDb.SaveChangesAsync(cancellationToken);

    return NoContent();
  }
}
