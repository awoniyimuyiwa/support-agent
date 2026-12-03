using Api.Contracts.Models.V1;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Microsoft.AspNetCore.SignalR.Client;

namespace Web.Client.Services;

public class TicketHubClient : IAsyncDisposable
{
    readonly HubConnection _hubConnection;

    Guid? _activeTicketId;

    public event Action<TicketMessageChunkEvent>? OnMessageChunkReceived;

    public event Action<TicketMessageSyncItem>? OnMessagePersistedReceived;
    
    public event Action<TicketStatusUpdatedEvent>? OnTicketStatusUpdatedReceived;

    public TicketHubClient(
        Uri hubUri, 
        string? serverCookieHeader = null,
        Func<Task<string?>>? accessTokenProvider = null)
    {
        _hubConnection = new HubConnectionBuilder()
            .WithUrl(hubUri, options =>
            {
                if (accessTokenProvider is not null)
                {
                    options.AccessTokenProvider = accessTokenProvider;
                }

                if (OperatingSystem.IsBrowser())
                {
                    options.HttpMessageHandlerFactory = innerHandler =>
                        new BrowserCookieHandler(innerHandler);
                }
                else if (!string.IsNullOrWhiteSpace(serverCookieHeader))
                {
                    options.Headers.Add("Cookie", serverCookieHeader);
                }
            })
            .WithAutomaticReconnect()
            .Build();

        _hubConnection.On<TicketMessageChunkEvent>(
            nameof(ITicketHubClient.ReceiveMessageChunk),
            chunk => OnMessageChunkReceived?.Invoke(chunk));

        _hubConnection.On<TicketMessageSyncItem>(
            nameof(ITicketHubClient.ReceiveMessagePersisted),
            message => OnMessagePersistedReceived?.Invoke(message));

        _hubConnection.On<TicketStatusUpdatedEvent>(
            nameof(ITicketHubClient.ReceiveStatusUpdated),
            status => OnTicketStatusUpdatedReceived?.Invoke(status));

        _hubConnection.Reconnected += async _ =>
        {
            if (_activeTicketId is { } ticketId)
            {
                await _hubConnection.InvokeAsync(
                    nameof(ITicketHubServer.Join),
                    ticketId);
            }
        };
    }

    public async Task EnsureStarted(CancellationToken cancellationToken = default)
    {
        if (_hubConnection.State == HubConnectionState.Disconnected)
        {
            await _hubConnection.StartAsync(cancellationToken);
        }
    }

    public async Task Join(
        Guid ticketId, 
        CancellationToken cancellationToken = default)
    {
        await EnsureStarted(cancellationToken);

        if (_activeTicketId is { } previousId && previousId != ticketId)
        {
            await _hubConnection.InvokeAsync(
                nameof(ITicketHubServer.Leave),
                previousId,
                cancellationToken);
        }

        _activeTicketId = ticketId;
        await _hubConnection.InvokeAsync(
            nameof(ITicketHubServer.Join),
            ticketId,
            cancellationToken);
    }

    public async Task Leave(
        Guid ticketId,
        CancellationToken cancellationToken = default)
    {
        if (_activeTicketId == ticketId)
        {
            _activeTicketId = null;
        }

        if (_hubConnection.State == HubConnectionState.Connected)
        {
            await _hubConnection.InvokeAsync(
                nameof(ITicketHubServer.Leave),
                ticketId,
                cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _hubConnection.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private class BrowserCookieHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            request.SetBrowserRequestCredentials(BrowserRequestCredentials.Include);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
