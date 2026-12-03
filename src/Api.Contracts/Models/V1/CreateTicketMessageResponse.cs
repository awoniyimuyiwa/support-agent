namespace Api.Contracts.Models.V1;

public record CreateTicketMessageResponse(
    IReadOnlyList<TicketMessageSyncItem> Items);
