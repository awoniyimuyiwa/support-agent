namespace Api.AI;

public record RequestContext(
    string UserId,
    string TenantId,
    IReadOnlyList<string> Roles,
    string? TraceId = null);
