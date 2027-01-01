using Microsoft.AspNetCore.Components.Web;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Settings;

namespace ControlR.Web.Client.Components.Shared;

public partial class DeviceOverviewGrid
{
  private string? _aliasValue;
  private bool _isEditingAlias;
  private bool _isSavingAlias;
  private string? _agentNameValue;
  private bool _isEditingAgentName;
  private bool _isSavingAgentName;

  [Inject]
  public required IClipboardManager ClipboardManager { get; init; }
  [Inject]
  public required IControlrApi ControlrApi { get; init; }
  [Parameter]
  [EditorRequired]
  public required InternalDtos.DeviceResponseDto Device { get; init; }
  [Inject]
  public required IDeviceStore DeviceStore { get; init; }
  [Inject]
  public required ILogger<DeviceOverviewGrid> Logger { get; init; }
  [CascadingParameter]
  public required Palette Palette { get; init; }
  [Inject]
  public required ISnackbar Snackbar { get; init; }
  [Inject]
  public required IHubConnection<IViewerHub> ViewerHub { get; init; }

  protected override Task OnInitializedAsync()
  {
    _aliasValue = Device.Alias;
    _agentNameValue = Device.AgentDisplayName;
    return base.OnInitializedAsync();
  }

  protected override void OnParametersSet()
  {
    _aliasValue = Device.Alias;
    if (!_isEditingAgentName)
    {
      _agentNameValue = Device.AgentDisplayName;
    }
    base.OnParametersSet();
  }

  private static List<ChartSeries<double>> GetDriveChartSeries(Drive drive)
  {
    var usedSpace = drive.TotalSize - drive.FreeSpace;
    var freeSpace = drive.FreeSpace;
    return
    [
      new ChartSeries<double>
      {
        Data = new List<double> { usedSpace, freeSpace }
      }
    ];
  }

  private static string? ValidateAlias(string? value)
  {
    if (value is not null && value.Length > 100)
    {
      return "Alias must be 100 characters or fewer.";
    }

    return null;
  }

  private void CancelEditAlias()
  {
    _isEditingAlias = false;
    _aliasValue = Device.Alias;
  }

  private async Task CopyDeviceId()
  {
    try
    {
      await ClipboardManager.SetText(Device.Id.ToString());
      Snackbar.Add("Device ID copied to clipboard.", Severity.Success);
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Failed to copy: {ex.Message}", Severity.Error);
    }
  }

  private string GetCurrentUsersDisplay()
  {
    if (Device.CurrentUsers == null || Device.CurrentUsers.Count == 0)
    {
      return "No active users";
    }

    if (Device.CurrentUsers.Count == 1)
    {
      return Device.CurrentUsers[0];
    }

    var currentUser = Device.CurrentUsers[0];
    var additionalUsersCount = Device.CurrentUsers.Count - 1;
    return $"{currentUser} and {additionalUsersCount} more";
  }

  private string GetUsedStorageDisplay()
  {
    var usedStorageGB = Device.UsedStorage.ToString("N0");
    var usedStoragePercent = (Device.UsedStoragePercent * 100).ToString("N2");
    return $"{usedStorageGB} GB ({usedStoragePercent}%)";
  }

  private async Task HandleAliasKeyDown(KeyboardEventArgs e)
  {
    if (e.Key == "Enter")
    {
      await SaveAlias();
    }
    else if (e.Key == "Escape")
    {
      CancelEditAlias();
    }
  }

  private async Task SaveAlias()
  {
    _isSavingAlias = true;

    try
    {
      var request = new InternalDtos.UpdateDeviceAliasRequestDto(Device.Id, _aliasValue);
      var result = await ControlrApi.Internal.Devices.UpdateDeviceAlias(request);

      if (result.IsSuccess)
      {
        var updatedDevice = result.Value;
        await DeviceStore.AddOrUpdate(updatedDevice);
        _aliasValue = updatedDevice.Alias;
        var refreshResult = await ViewerHub.Server.RefreshDeviceInfo2(new(Device.Id));
        if (!refreshResult.IsSuccess)
        {
          Logger.LogWarning("Failed to refresh device info after alias update for {DeviceId}: {Reason}", Device.Id, refreshResult.Reason);
        }
        Snackbar.Add("Alias updated.", Severity.Success);
        _isEditingAlias = false;
      }
      else
      {
        Snackbar.Add("Failed to update alias.", Severity.Error);
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Failed to update alias for device {DeviceId}.", Device.Id);
      Snackbar.Add("Failed to update alias.", Severity.Error);
    }
    finally
    {
      _isSavingAlias = false;
      await InvokeAsync(StateHasChanged);
    }
  }

  private void StartEditAlias()
  {
    _isEditingAlias = true;
  }

  private static string? ValidateAgentName(string? value)
  {
    return TenantSettingDefinitions.GetAgentDisplayNameError(value);
  }

  private void StartEditAgentName()
  {
    _isEditingAgentName = true;
  }

  private void CancelEditAgentName()
  {
    _isEditingAgentName = false;
    _agentNameValue = Device.AgentDisplayName;
  }

  private async Task HandleAgentNameKeyDown(KeyboardEventArgs e)
  {
    if (e.Key == "Enter")
    {
      await SaveAgentName();
    }
    else if (e.Key == "Escape")
    {
      CancelEditAgentName();
    }
  }

  private async Task SaveAgentName()
  {
    var normalized = string.IsNullOrWhiteSpace(_agentNameValue) ? null : _agentNameValue.Trim();
    if (TenantSettingDefinitions.GetAgentDisplayNameError(normalized) is { } validationError)
    {
      Snackbar.Add(validationError, Severity.Error);
      return;
    }

    _isSavingAgentName = true;

    try
    {
      var request = new InternalDtos.UpdateDeviceAgentNameRequestDto(Device.Id, normalized);
      var result = await ControlrApi.Internal.Devices.UpdateDeviceAgentName(request);

      if (result.IsSuccess)
      {
        var updatedDevice = result.Value;
        await DeviceStore.AddOrUpdate(updatedDevice);
        _agentNameValue = updatedDevice.AgentDisplayName;
        Snackbar.Add("Agent name updated. Devices apply it within a few minutes.", Severity.Success);
        _isEditingAgentName = false;
      }
      else
      {
        Snackbar.Add("Failed to update agent name.", Severity.Error);
      }
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Failed to update agent name for device {DeviceId}.", Device.Id);
      Snackbar.Add("Failed to update agent name.", Severity.Error);
    }
    finally
    {
      _isSavingAgentName = false;
      await InvokeAsync(StateHasChanged);
    }
  }
}
