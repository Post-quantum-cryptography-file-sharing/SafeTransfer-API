namespace SafeTransfer_API.DTOs;

public record CreateLinkRequest(DateTime? ExpiresAt, string? Password);
