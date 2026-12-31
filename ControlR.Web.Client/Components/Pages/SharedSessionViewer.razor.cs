using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ControlR.Web.Client.Components.Pages;

/// <summary>
/// The read-only co-viewer for a shared remote-control (fan-out) session. An invited technician opens
/// /shared-view/{SessionId}?token={viewerToken}; this connects to the fan-out endpoint as a viewer and
/// decodes the producer's frames onto a canvas. It sends no input — the primary technician drives.
/// </summary>
public partial class SharedSessionViewer : ComponentBase, IAsyncDisposable
{
  private const string ModulePath = "./Components/Pages/SharedSessionViewer.razor.js";

  private readonly string _canvasId = $"shared-view-{Guid.NewGuid():N}";
  private readonly CancellationTokenSource _cts = new();

  private bool _connected;
  private string? _error;
  private IJSObjectReference? _module;
  private Task? _streamTask;

  // Co-viewer chat: available only when this viewer is authorized to chat on the session's device.
  private bool _canChat;
  private bool _chatOpen;
  private bool _chatSetupDone;
  private Guid _chatDeviceId;
  private MudTextField<string>? _chatInput;
  private ElementReference _chatMessagesContainer;

  [Parameter]
  public Guid SessionId { get; set; }

  [SupplyParameterFromQuery(Name = "token")]
  public string? Token { get; set; }

  [Inject]
  public required ISharedSessionViewerClient ViewerClient { get; init; }

  [Inject]
  public required NavigationManager Navigation { get; init; }

  [Inject]
  public required IJSRuntime Js { get; init; }

  [Inject]
  public required IJsInterop JsInterop { get; init; }

  [Inject]
  public required ILogger<SharedSessionViewer> Logger { get; init; }

  [Inject]
  public required IHubConnection<IViewerHub> ViewerHub { get; init; }

  [Inject]
  public required IChatState ChatState { get; init; }

  [Inject]
  public required IMessenger Messenger { get; init; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  public async ValueTask DisposeAsync()
  {
    try
    {
      Messenger.UnregisterAll(this);
      if (_canChat)
      {
        ChatState.Clear();
      }
    }
    catch
    {
      // Non-fatal during teardown.
    }

    await _cts.CancelAsync();

    if (_streamTask is not null)
    {
      try
      {
        await _streamTask;
      }
      catch
      {
        // Shutting down.
      }
    }

    try
    {
      if (_module is not null)
      {
        await _module.InvokeVoidAsync("disposeViewer", _canvasId);
        await _module.DisposeAsync();
      }
    }
    catch
    {
      // The circuit may already be gone.
    }

    await ViewerClient.DisposeAsync();
    _cts.Dispose();
    GC.SuppressFinalize(this);
  }

  protected override async Task OnAfterRenderAsync(bool firstRender)
  {
    if (!firstRender)
    {
      return;
    }

    if (string.IsNullOrWhiteSpace(Token))
    {
      _error = "This co-view link is missing its access token.";
      StateHasChanged();
      return;
    }

    try
    {
      _module = await Js.InvokeAsync<IJSObjectReference>("import", ModulePath);

      // Fail loudly in a browser that can't decode the stream (e.g. a locked-down or outdated one)
      // rather than connecting and showing a black canvas forever.
      var unsupportedReason = await _module.InvokeAsync<string>("getUnsupportedReason");
      if (!string.IsNullOrEmpty(unsupportedReason))
      {
        Logger.LogWarning("Co-view not supported in this browser: {Reason}", unsupportedReason);
        _error = unsupportedReason;
        StateHasChanged();
        return;
      }

      await _module.InvokeAsync<bool>("initializeViewer", _canvasId);
      _streamTask = StreamAsync();
      await TrySetupChatAsync();
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Failed to initialize the shared-session co-viewer.");
      _error = "Could not start the co-viewer.";
      StateHasChanged();
    }
  }

  /// <summary>
  /// Enables chat only when this co-viewer is authorized to chat on the session's device. The server
  /// returns the device/desktop coordinates only in that case, so a viewer without the chat permission
  /// simply gets no chat UI rather than a composer whose sends would be refused.
  /// </summary>
  private async Task TrySetupChatAsync()
  {
    if (_chatSetupDone)
    {
      return;
    }
    _chatSetupDone = true;

    try
    {
      if (!ViewerHub.IsConnected)
      {
        return;
      }

      var result = await ViewerHub.Server.GetSharedSessionChatContext(new(SessionId));
      if (!result.IsSuccess || result.Value is null)
      {
        // Not authorized to chat (or session gone) — leave the co-view read-only.
        return;
      }

      var ctx = result.Value;
      ChatState.Clear();
      ChatState.CurrentSession = new DesktopSession
      {
        SystemSessionId = ctx.SystemSessionId,
        ProcessId = ctx.ProcessId,
      };
      ChatState.SessionId = Guid.NewGuid();

      Messenger.Register<DtoReceivedMessage<ChatResponseHubDto>>(this, HandleChatResponseReceived);

      _canChat = true;
      _chatDeviceId = ctx.DeviceId;
      await InvokeAsync(StateHasChanged);
    }
    catch (Exception ex)
    {
      Logger.LogWarning(ex, "Could not set up co-viewer chat; continuing read-only.");
    }
  }

  private void ToggleChat()
  {
    _chatOpen = !_chatOpen;
  }

  private async Task HandleChatResponseReceived(object subscriber, DtoReceivedMessage<ChatResponseHubDto> message)
  {
    var response = message.Dto;
    if (response.SessionId != ChatState.SessionId)
    {
      return;
    }

    ChatState.ChatMessages.Add(new ChatMessage
    {
      Message = response.Message,
      SenderName = response.SenderUsername,
      Timestamp = response.Timestamp,
      IsFromViewer = false,
      Kind = response.Kind,
    });

    await InvokeAsync(StateHasChanged);
    await TryScrollChatToEnd();
  }

  private async Task HandleChatKeyDown(KeyboardEventArgs args)
  {
    if (args.Key != "Enter")
    {
      return;
    }

    if (ChatState.EnableMultiline && args.CtrlKey)
    {
      await SendMessage();
    }
    else if (!ChatState.EnableMultiline)
    {
      await SendMessage();
    }
  }

  private async Task SendMessage()
  {
    if (string.IsNullOrWhiteSpace(ChatState.NewMessage))
    {
      return;
    }

    var text = ChatState.NewMessage.Trim();
    ChatState.NewMessage = string.Empty;

    if (!await SendText(text))
    {
      ChatState.NewMessage = text;
    }

    if (_chatInput is not null)
    {
      await _chatInput.FocusAsync();
    }
  }

  private async Task SendQuickReply(string text)
  {
    await SendText(text);
    if (_chatInput is not null)
    {
      await _chatInput.FocusAsync();
    }
  }

  private async Task<bool> SendText(string messageText)
  {
    if (string.IsNullOrWhiteSpace(messageText) || !_canChat || ChatState.CurrentSession is null)
    {
      return false;
    }

    try
    {
      var newMessage = messageText.Trim();

      var chatDto = new ChatMessageHubDto(
        _chatDeviceId,
        ChatState.SessionId,
        newMessage,
        string.Empty, // SenderName set in the hub
        string.Empty, // SenderEmail set in the hub
        ChatState.CurrentSession.SystemSessionId,
        ChatState.CurrentSession.ProcessId,
        DateTimeOffset.Now,
        Kind: ChatMessageKind.TextSend);

      var chatMessage = new ChatMessage
      {
        Message = newMessage,
        SenderName = "You",
        Timestamp = DateTimeOffset.Now,
        IsFromViewer = true,
        Kind = ChatMessageKind.TextSend,
      };

      ChatState.ChatMessages.Add(chatMessage);

      var result = await ViewerHub.Server.SendChatMessage2(chatDto);
      if (!result.IsSuccess)
      {
        Logger.LogError("Failed to send co-viewer chat message: {Error}", result.Reason);
        Snackbar.Add("Failed to send message", Severity.Error);
        _ = ChatState.ChatMessages.Remove(chatMessage);
        return false;
      }

      await InvokeAsync(StateHasChanged);
      await TryScrollChatToEnd();
      return true;
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error sending co-viewer chat message.");
      Snackbar.Add("Error sending message", Severity.Error);
      return false;
    }
  }

  private async Task TryScrollChatToEnd()
  {
    try
    {
      await JsInterop.ScrollToEnd(_chatMessagesContainer);
    }
    catch
    {
      // Non-fatal.
    }
  }

  private async Task StreamAsync()
  {
    var baseUri = new Uri(Navigation.BaseUri);
    try
    {
      await foreach (var packet in ViewerClient.StreamFramesAsync(baseUri, SessionId, Token!, _cts.Token))
      {
        if (_module is null)
        {
          return;
        }

        if (!_connected)
        {
          _connected = true;
          await InvokeAsync(StateHasChanged);
        }

        await _module.InvokeAsync<bool>(
          "drawVideoPacket",
          _canvasId,
          packet.PacketData,
          packet.Timestamp,
          packet.IsKeyFrame);
      }

      // The stream ended (producer left or session ended).
      if (!_cts.IsCancellationRequested)
      {
        _error = "The session ended.";
        _connected = false;
        await InvokeAsync(StateHasChanged);
      }
    }
    catch (OperationCanceledException)
    {
      // Leaving the page.
    }
    catch (Exception ex)
    {
      Logger.LogError(ex, "Error while streaming the shared session.");
      _error = "The co-view connection was lost.";
      await InvokeAsync(StateHasChanged);
    }
  }
}
