using Api.Contracts.Models.V1;
using Api.Extensions;
using Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Api.Hubs;

[Authorize]
public class TicketHub(ITicketRepository ticketRepository) : Hub<ITicketHubClient>, ITicketHubServer
{
    public static string UserGroup(Guid ticketId) => $"ticket:{ticketId}:user";
    public static string AdminGroup(Guid ticketId) => $"ticket:{ticketId}:admin";
    public const string AllAdminsGroup = "tickets:admin";

    public override async Task OnConnectedAsync()
    {
        if (Context.User?.IsInRole(Domain.Shared.Constants.AdminRoleName) == true)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, AllAdminsGroup);
        }

        await base.OnConnectedAsync();
    }

    public async Task Join(Guid ticketId)
    {
        var isAdmin = Context.User?.IsInRole(Domain.Shared.Constants.AdminRoleName) == true;
        var userId = Context.User!.UserId;

        // Verify ticket exists and (if not admin) belongs to the calling user
        if (!isAdmin)
        {
            var ticket = await ticketRepository.Get(
                t => t.ExternalId == ticketId && t.UserId == userId,
                Context.ConnectionAborted) ?? throw new HubException("Ticket not found.");
        }
        else
        {
            var ticket = await ticketRepository.Get(
                t => t.ExternalId == ticketId,
                Context.ConnectionAborted) ?? throw new HubException("Ticket not found.");
        }
      
        var group = isAdmin ? AdminGroup(ticketId) : UserGroup(ticketId);
        await Groups.AddToGroupAsync(Context.ConnectionId, group);
    }

    public async Task Leave(Guid ticketId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, UserGroup(ticketId));
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, AdminGroup(ticketId));
    }
}
