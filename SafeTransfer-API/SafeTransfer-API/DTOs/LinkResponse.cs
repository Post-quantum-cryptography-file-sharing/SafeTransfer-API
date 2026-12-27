namespace SafeTransfer_API.DTOs;

public record LinkResponse(Guid Id, string? Secret, DateTime CreatedAt, DateTime ExpiresAt, bool HasPassword);

public record CreatedLinkResponse(Guid Id, string Secret, DateTime ExpiresAt, bool HasPassword);

public record LinkInfoResponse(bool RequiresPassword);

public record LinkBatchResponse(string Title, string OwnerName, DateTime ExpiresAt, List<FileResponse> Files, string Status);
