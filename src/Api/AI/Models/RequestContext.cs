namespace Api.AI.Models;

public record RequestContext(
    string UserId,
    string TenantId,
    IReadOnlyList<string> Roles,
    string? TraceId = null);
