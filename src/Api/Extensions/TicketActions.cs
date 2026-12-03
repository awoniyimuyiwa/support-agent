using Api.Contracts.Models.V1;
using Application.Contracts;
using Domain;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Api.Extensions;

public static class TicketActions
{
    extension(ControllerBase controller)
    {
        public async Task<ActionResult<CreateTicketMessageResponse>> CreateMessages(
           CreateTicketMessageRequest request,
           ITicketRepository ticketRepository,
           ITicketService ticketService,
           bool isAdmin)
        {
            if (request.Items.Count == 0)
            {
                return controller.StatusCode(
                    StatusCodes.Status201Created,
                    new CreateTicketMessageResponse([]));
            }

            var currentUserId = controller.User.UserId;
            var cancellationToken = controller.HttpContext.RequestAborted;

            await Validate(
                controller,
                request.Items,
                ticketRepository,
                userId: isAdmin ? null : currentUserId,
                cancellationToken);

            if (!controller.ModelState.IsValid)
            {
                return controller.ValidationProblem(controller.ModelState);
            }

            var dtos = request.Items
                .Select(i => new CreateTicketMessageDto(
                    i.Id,
                    i.TicketId,
                    i.Content,
                    i.CreatedAt))
                .ToList();

            var created = await ticketService.AddMessages(
                dtos,
                currentUserId,
                isAdmin,
                cancellationToken);

            return controller.StatusCode(
                StatusCodes.Status201Created,
                new CreateTicketMessageResponse([.. created.Select(m => m.Model)]));
        }

        public async Task<ActionResult<DeltaResponse<TicketSyncResponseItem>>> StreamDeltas(
            string? next,
            int pageSize,
            IDataProtector dataProtector,
            ITicketRepository ticketRepository,
            TimeProvider timeProvider,
            bool isAdmin)
        {
            var cursor = next.ToDeltaCursor<TicketSyncResponseItem>(dataProtector);

            if (!string.IsNullOrWhiteSpace(next) && cursor is null)
            {
                controller.ModelState.AddModelError(nameof(next), Contracts.Constants.InvalidErrorMessage);
                return controller.ValidationProblem();
            }

            var until = timeProvider.GetUtcNow();

            var cursorList = await ticketRepository.StreamDeltas(
                cursor,
                until,
                userId: isAdmin ? null : controller.User.UserId,
                pageSize,
                controller.HttpContext.RequestAborted);

            return controller.Ok(new DeltaResponse<TicketSyncResponseItem>(
                [.. cursorList.Items.Select(t => t.Model)],
                cursorList.Next,
                until));
        }

        public async Task<ActionResult<DeltaResponse<TicketMessageSyncItem>>> StreamMessageDeltas(
            string? next,
            Guid? ticketId,
            int pageSize,
            IDataProtector dataProtector,
            ITicketRepository ticketRepository,
            TimeProvider timeProvider,
            bool isAdmin)
        {
            var cursor = next.ToDeltaCursor<TicketMessageSyncItem>(dataProtector);

            if (!string.IsNullOrWhiteSpace(next) && cursor is null)
            {
                controller.ModelState.AddModelError(nameof(next), Contracts.Constants.InvalidErrorMessage);
                return controller.ValidationProblem();
            }

            var until = timeProvider.GetUtcNow();

            var cursorList = await ticketRepository.StreamMessageDeltas(
                cursor,
                until,
                includeInternalTraces: isAdmin,
                userId: isAdmin ? null : controller.User.UserId,
                ticketId,
                pageSize,
                controller.HttpContext.RequestAborted);

            return controller.Ok(new DeltaResponse<TicketMessageSyncItem>(
                [.. cursorList.Items.Select(t => t.Model)],
                cursorList.Next,
                until));
        }
    }

    private static async Task Validate(
        ControllerBase controller,
        IReadOnlyList<CreateTicketMessageRequestItem> items,
        ITicketRepository ticketRepository,
        long? userId,
        CancellationToken cancellationToken)
    {
        var ticketIds = items
            .Select(i => i.TicketId)
            .Distinct()
            .ToList();
        var validTicketIds = await ticketRepository.GetValidIds(
            ticketIds,
            userId,
            cancellationToken);

        var messageIds = items
            .Select(i => i.Id)
            .Distinct()
            .ToList();
        var existingMessageIds = await ticketRepository.GetExistingMessageIds(
            messageIds,
            cancellationToken);

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];

            if (!validTicketIds.Contains(item.TicketId))
            {
                var key = $"{nameof(CreateTicketMessageRequest.Items)}[{i}].{nameof(CreateTicketMessageRequestItem.TicketId)}";
                controller.ModelState.AddModelError(key, Contracts.Constants.InvalidErrorMessage);
            }

            if (existingMessageIds.Contains(item.Id))
            {
                var key = $"{nameof(CreateTicketMessageRequest.Items)}[{i}].{nameof(CreateTicketMessageRequestItem.Id)}";
                controller.ModelState.AddModelError(key, Contracts.Constants.AlreadyExistsErrorMessage);
            }
        }
    }
}
