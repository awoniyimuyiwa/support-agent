using Api.Attributes;
using Api.Contracts.Models.V1;
using Api.Extensions;
using Application.Contracts;
using Asp.Versioning;
using Domain;
using Domain.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;

namespace Api.Controllers.V1.Admin;

[ApiController]
[ApiVersion("1.0")]
[Authorize(Roles = Domain.Shared.Constants.AdminRoleName)]
[Route("v{version:apiVersion}/admin/tickets")]
public class TicketsController(
    IDataProtector dataProtector,
    ITicketRepository ticketRepository,
    ITicketService ticketService,
    TimeProvider timeProvider) : ControllerBase
{
    /// <summary>
    /// Creates a batch of support administrator replies across one or more tickets.
    /// </summary>
    /// <param name="request">The batch of administrator replies to persist.</param>
    /// <response code="201">When there are no errors</response>
    /// <response code="400">When there are validation errors</response>
    /// <response code="401">When user is not authenticated.</response>
    /// <response code="403">When the user is not authorized to access this resource.</response>
    [HttpPost("messages")]
    [Idempotent]
    [ProducesResponseType(typeof(CreateTicketMessageResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<ActionResult<CreateTicketMessageResponse>> CreateMessages(
        [FromBody] CreateTicketMessageRequest request)
        => this.CreateMessages(
            request, 
            ticketRepository,
            ticketService,
            isAdmin: true);

    /// <summary>
    /// Streams ticket deltas using cursor-based pagination.
    /// </summary>
    /// <param name="next">The opaque encrypted cursor token from the previous response. Pass null for the first page.</param>
    /// <param name="pageSize">The number of records per page chunk slice.</param>
    /// <response code="200">When there are no errors</response>
    [HttpGet("stream-deltas")]
    [ProducesResponseType(typeof(DeltaResponse<TicketSyncResponseItem>), StatusCodes.Status200OK)]
    public Task<ActionResult<DeltaResponse<TicketSyncResponseItem>>> StreamDeltas(
        [FromQuery][MaxLength(Domain.Shared.Constants.StringMaxLength)] string? next,
        [FromQuery] int pageSize = Domain.Shared.Constants.MaxPageSize)
         => this.StreamDeltas(
             next,
             pageSize,
             dataProtector,
             ticketRepository,
             timeProvider,
             isAdmin: true);

    /// <summary>
    /// Streams ticket message deltas for administrative offline-first synchronization.
    /// </summary>
    /// <remarks>
    /// Returns all messages created or updated up to the synchronization boundary, including internal AI agent
    /// reasoning (<see cref="TicketMessageSender.InternalAgent"/>), tool calls (<see cref="TicketMessageSender.InternalTool"/>),
    /// and system events (<see cref="TicketMessageSender.System"/>).
    ///
    /// Supply <paramref name="ticketId"/> to scope the delta stream to a single ticket, or omit it to sync deltas across all tickets.
    /// </remarks>
    /// <param name="next">The opaque encrypted cursor token from the previous response. Pass null for the first page.</param>
    /// <param name="ticketId">Optional external GUID of a specific ticket to filter messages for.</param>
    /// <param name="pageSize">The number of records per page chunk slice.</param>
    /// <response code="200">When there are no errors</response>
    [HttpGet("messages/stream-deltas")]
    [ProducesResponseType(typeof(DeltaResponse<TicketMessageSyncItem>), StatusCodes.Status200OK)]
    public Task<ActionResult<DeltaResponse<TicketMessageSyncItem>>> StreamMessageDeltas(
        [FromQuery][MaxLength(Domain.Shared.Constants.StringMaxLength)] string? next,
        [FromQuery] Guid? ticketId = null,
        [FromQuery, Range(Domain.Shared.Constants.MinPageSize, Domain.Shared.Constants.MaxPageSize)] int pageSize = Domain.Shared.Constants.MaxPageSize)
        => this.StreamMessageDeltas(
            next,
            ticketId,
            pageSize,
            dataProtector,
            ticketRepository, 
            timeProvider,
            isAdmin: true);

    /// <summary>
    /// Synchronizes an offline batch of tickets with the server.
    /// </summary>
    /// <param name="request">Batch of offline modifications.</param>
    /// <response code="200">When there are no errors (there could still be conflicts to resolve)</response>
    /// <response code="401">When user is not authenticated.</response>
    /// <response code="409">When there are conflicts during synchronization.</response>
    [HttpPost("sync")]
    [Idempotent]
    [ProducesResponseType(typeof(SyncResponse<TicketSyncResponseItem>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SyncResponse<TicketSyncResponseItem>>> Sync(
        [FromBody] FullTicketSyncRequest request)
    {
        // Any thrown exception bubbles up to the global exception handler
        var conflicts = await ticketService.Sync(   
            request.Dto,
            User.UserId,
            isAdmin: true,
            HttpContext.RequestAborted);

        return Ok(new SyncResponse<TicketSyncResponseItem>([.. conflicts.Select(t => t.Model)]));
    }
}

