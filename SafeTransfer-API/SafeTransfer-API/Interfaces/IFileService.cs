using SafeTransfer_API.DTOs;

namespace SafeTransfer_API.Services;

public interface IFileService
{
    Task<ServiceResult<BatchResponse>> UploadAsync(string ownerId, UploadRequest request, CancellationToken ct);
    Task EncryptBatchAsync(Guid batchId, CancellationToken ct);
    Task<ServiceResult<bool>> DeleteBatchAsync(Guid batchId, string userId);
    Task<List<BatchResponse>> GetMyBatchesAsync(string userId);
    Task<List<SharedBatchResponse>> GetSharedWithMeAsync(string userId);
    Task<ServiceResult<BatchResponse>> GetBatchAsync(Guid batchId, string userId);

    Task<ServiceResult<BatchResponse>> AddRecipientsAsync(Guid batchId, string userId,
        RecipientRequest request);

    Task<ServiceResult<BatchResponse>> ReplaceRecipientsAsync(Guid batchId, string userId, RecipientRequest request);
    Task<ServiceResult<BatchResponse>> RemoveRecipientsAsync(Guid batchId, Guid targetId, string userId);
    Task<ServiceResult<FileDownload>> OpenDownloadAsync(Guid fileId, string userId, CancellationToken ct);

    Task<ServiceResult<CreatedLinkResponse>> CreateLinkAsync(Guid batchId, string userId, CreateLinkRequest request);
    Task<ServiceResult<List<LinkResponse>>> GetLinksAsync(Guid batchId, string userId);
    Task<ServiceResult<List<LinkResponse>>> RevokeLinkAsync(Guid batchId, Guid linkId, string userId);
    Task<ServiceResult<LinkInfoResponse>> GetLinkInfoAsync(Guid linkId);
    Task<ServiceResult<LinkBatchResponse>> OpenLinkAsync(Guid linkId, OpenLinkRequest request, CancellationToken ct);
    Task<ServiceResult<FileDownload>> DownloadLinkFileAsync(Guid linkId, Guid fileId, OpenLinkRequest request, CancellationToken ct);
}