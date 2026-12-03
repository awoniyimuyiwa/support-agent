using Domain.Shared;

namespace Web.Client.Data;

public class TicketMessage : ISyncableEntity, IHasFile
{
    public Guid Id { get; set; }

    public Guid TicketId { get; set; }

    public string Content { get; set; } = string.Empty;

    public TicketMessageSender Sender { get; set; }

    public string? SourceName { get; set; }

    public Guid? StoredFileId { get; set; }

    public StoredFile? StoredFile { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public string? ConcurrencyStamp { get; set; }

    public string? LocalConcurrencyStamp { get; set; }

    public bool IsDeleted { get; set; }

    public string? SerializedErrors { get; set; }

    public SyncStatus SyncStatus { get; set; } = SyncStatus.Synced;
}
