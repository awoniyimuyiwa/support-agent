using Api.Contracts.Attributes;
using Domain.Shared;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Api.Contracts.Models.V1;

public record DocumentSyncRequest(
    [Required][UniqueMax(maxLength: Constants.MaxLengthOfList, UniquePropertyName = nameof(DocumentSyncItem.Id))][UniqueMax(maxLength: Constants.MaxLengthOfList, UniquePropertyName = nameof(DocumentSyncItem.Name))] List<DocumentSyncItem> Items,
    [EnumDataType(typeof(SyncBehavior))][property: JsonConverter(typeof(JsonStringEnumConverter))] SyncBehavior Behavior = SyncBehavior.Default)
{
    public List<DocumentSyncItem> Items { get; init; } = Items ?? [];
}

public record DocumentSyncItem(
    [RequiredNotDefault] Guid Id,
    [RequiredNotDefault][Display(Name = "Category")] Guid CategoryId,
    [Required][MinLength(Domain.Shared.Constants.StringMinLength)][MaxLength(Domain.Shared.Constants.StringMaxLength)] string Name,
    [RequiredNotDefault] DateTimeOffset CreatedAt,
    [RequiredNotDefault] DateTimeOffset UpdatedAt,
    [MaxLength(Domain.Shared.Constants.StringMaxLength)] string? ConcurrencyStamp,
    bool IsDeleted) : ISyncableModel;