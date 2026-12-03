namespace Api.AI.Models;

public record QaVerificationResult(
    bool IsApproved,
    string Feedback,
    string? RevisedReply);
