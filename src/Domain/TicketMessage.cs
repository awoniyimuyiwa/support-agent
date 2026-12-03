using Domain.Shared;

namespace Domain;

/// <summary>
/// Represents a single message or internal agent/tool trace entry within a <see cref="Ticket"/>.
/// </summary>
/// <remarks>
/// Visibility rules:
/// <list type="bullet">
///   <item>
///     <description>
///       <b>Ordinary Users (<c>!isAdmin</c>):</b> Filter to <see cref="TicketMessageSender.User"/>, <see cref="TicketMessageSender.Assistant"/>, and <see cref="TicketMessageSender.Admin"/>
///       (hides <see cref="TicketMessageSender.InternalAgent"/>, <see cref="TicketMessageSender.InternalTool"/>, and <see cref="TicketMessageSender.System"/> traces).
///     </description>
///   </item>
///   <item>
///     <description>
///       <b>Admins (<c>isAdmin</c>):</b> Return all messages in deterministic chronological order
///       (<c>OrderBy(m =&gt; m.CreatedAt).ThenBy(m =&gt; m.Id)</c>), including internal agent/tool traces and <see cref="SourceName"/>.
///       Tie-breaking by <c>Id</c> ensures multiple traces emitted within the same millisecond appear in exact insertion order.
///     </description>
///   </item>
/// </list>
/// </remarks>
public class TicketMessage : AuditedEntity
{
    public string Content { get; set; } = string.Empty;

    public TicketMessageSender Sender { get; set; }

    /// <summary>
    /// Optional tool name or agent identifier (e.g., "UpdateTicketStatus", "SearchKnowledgeBase", "SupportAgent")
    /// for admin audit visibility on internal messages.
    /// </summary>
    public string? SourceName { get; set; }

    public long TicketId { get; protected set; }

    public Ticket Ticket
    {
        get;
        protected set
        {
            field = value;
            if (value != null)
            {
                TicketId = value.Id;
            }
        }
    } = null!;

    /// <summary>
    /// Null when sent by the AI agent; populated when sent by a customer or human admin.
    /// </summary>
    public long? UserId { get; protected set; }

    public ApplicationUser? User
    {
        get;
        protected set
        {
            field = value;
            if (value != null)
            {
                UserId = value.Id;
            }
        }
    }

    public TicketMessage() { }

    public TicketMessage(
        Guid externalId,
        string content,
        TicketMessageSender sender,
        Ticket ticket,
        long? userId = null,
        string? sourceName = null)
    {
        ExternalId = externalId;
        Content = content;
        Sender = sender;
        SourceName = sourceName;
        Ticket = ticket;
        UserId = userId;
    }
}
