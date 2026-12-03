using Api.Contracts.Models.V1;
using Api.Contracts.Models.V1.BackgroundJobs;
using Api.Services;
using Domain;
using Domain.BackgroundJobs;
namespace Api.Extensions;

public static class DtoMappers
{
    extension(AuditLogDto dto)
    {
        // var model = myDto.Model;
        public AuditLogResponse Model =>
            new(dto.Id,
                dto.BrowserInfo,
                dto.Duration,
                dto.Exception,
                dto.HttpMethod,
                dto.IpAddress,
                dto.RequestId,
                dto.StatusCode,
                dto.Timestamp,
                dto.Url,
                dto.UserId);
    }

    extension(AuditLogActionDto dto)
    {
        // Converted into an expression-bodied instance property
        public AuditLogActionResponse Model =>
            new(
                dto.ExecutionTime,
                dto.MethodName,
                dto.Parameters,
                dto.ServiceName);
    }

    extension(BackgroundJobDto dto)
    {
        public BackgroundJobResponse Model =>
            new(
                dto.Id,
                dto.Attempts,
                dto.Error,
                dto.MaxRetries,
                dto.Payload,
                dto.Priority,
                dto.ScheduledFor,
                dto.SourceId,
                dto.Status,
                dto.TraceId,
                dto.Type,
                dto.CreatedAt,
                dto.UpdatedAt,
                dto.ConcurrencyStamp);
    }

    extension(BackgroundServiceStatDto dto)
    {
        public BackgroundServiceStatResponse Model =>
            new(
                dto.Id,
                dto.Details,
                dto.LastRunAt,
                dto.Total,
                dto.TotalInLastRun,
                dto.Type);
    }

    extension(EntityChangeDto dto)
    {
        public EntityChangeResponse Model =>
            new(
                dto.EntityName,
                dto.NewValues,
                dto.OldValues,
                dto.Type);
    }

    extension(FullAuditLogDto dto)
    {
        public FullAuditLogResponse Model =>
            new(
                dto.Id,
                dto.BrowserInfo,
                dto.Duration,
                dto.Exception,
                dto.HttpMethod,
                dto.IpAddress,
                dto.RequestId,
                dto.StatusCode,
                dto.Timestamp,
                dto.Url,
                dto.UserId,
                [.. dto.AuditLogActions.Select(a => a.Model)],
                [.. dto.EntityChanges.Select(e => e.Model)]);
    }

    extension(DocumentCategoryDto dto)
    {
        public DocumentCategorySyncItem Model =>
            new(
                dto.Id,
                dto.Description,
                dto.Name,
                dto.CreatedAt,
                dto.UpdatedAt,
                dto.ConcurrencyStamp,
                dto.IsDeleted);
    }

    extension(DocumentDto dto)
    {
        public DocumentSyncItem Model =>
            new(
                dto.Id,
                dto.CategoryId,
                dto.Name,
                dto.CreatedAt,
                dto.UpdatedAt,
                dto.ConcurrencyStamp,
                dto.IsDeleted);
    }

    extension(DocumentVersionDto dto)
    {
        public DocumentVersionSyncItem Model => 
            new(    
                dto.Id,
                dto.ContentHash,
                dto.DocumentId,
                dto.CreatedAt,
                dto.UpdatedAt,
                dto.ConcurrencyStamp,
                dto.IsDeleted);
    }

    extension(TicketDto dto)
    {
        public TicketSyncResponseItem Model =>
            new(
                dto.Id,
                dto.CreatedByUserId,
                dto.Description,
                dto.Priority,
                dto.Status,
                dto.Title,
                dto.CreatedAt,
                dto.UpdatedAt,
                dto.ConcurrencyStamp,
                dto.IsDeleted);
    }

    extension(TicketMessageDto dto)
    {
        public TicketMessageSyncItem Model =>
            new(
                dto.Id,
                dto.TicketId,
                dto.Content,
                dto.Sender,
                dto.SourceName,
                dto.CreatedAt,
                dto.UpdatedAt,
                dto.IsDeleted);
    }

    extension(UserDto dto)
    {
        public UserResponse Model =>
            new(
                dto.Email,
                dto.FirstName,
                dto.Id,
                dto.IsEmailConfirmed,
                dto.LastName,
                dto.LockoutEnd,
                dto.UserName,
                dto.CreatedAt,
                dto.UpdatedAt,
                dto.ConcurrencyStamp);
    }

    extension(UserSessionDto dto)
    {
        public UserSessionResponse Model =>
            new(
                Id: dto.SessionIdHash,
                AuthScheme: dto.AuthScheme,
                CorrelationId: dto.CorrelationId,
                DeviceInfo: dto.DeviceInfo,
                IpAddress: dto.IpAddress,
                LastSeen: dto.LastSeen,
                Location: dto.Location,
                LoginTime: dto.LoginTime);
    }

    extension<TSource>(CursorList<TSource> source) where TSource : class
    {
        // Exposes a generic method to handle the destination mapping projection
        public CursorListResponse<TDestination> ToModelList<TDestination>(Func<TSource, TDestination> selector)
            where TDestination : class
        {
            var mappedItems = source.Items
                .Select(selector)
                .ToList();

            return new CursorListResponse<TDestination>(
                Items: mappedItems,
                Next: source.Next,
                PageSize: source.PageSize);
        }
    }

    extension<TSource>(PaginatedList<TSource> source) where TSource : class
    {
        public PaginatedListResponse<TDestination> ToModelList<TDestination>(Func<TSource, TDestination> selector)
            where TDestination : class
        {
            var mappedItems = source.Items
                .Select(selector)
                .ToList();

            return new PaginatedListResponse<TDestination>(
                Items: mappedItems,
                TotalCount: source.TotalCount,
                PageNumber: source.PageNumber,
                TotalPages: source.TotalPages,
                HasPreviousPage: source.HasPreviousPage,
                HasNextPage: source.HasNextPage);
        }
    }
}
