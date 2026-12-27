using Microsoft.AspNetCore.Mvc;
using SafeTransfer_API.DTOs;
using SafeTransfer_API.Services;

namespace SafeTransfer_API.Controllers;

[Route("api/[controller]")]
public class BatchController : AppControllerBase
{
    private readonly IFileService _fileService;
    
    public BatchController(IFileService fileService) 
    {
        _fileService = fileService;
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<BatchResponse>> Get(Guid id)
        => ToActionResult(await _fileService.GetBatchAsync(id, CurrentUserId));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var result = await _fileService.DeleteBatchAsync(id, CurrentUserId);
        return result.Status == ServiceStatus.Ok ? NoContent() : ToActionResult(result).Result!;
    }

    [HttpPost("{id:guid}/recipients")]
    public async Task<ActionResult<BatchResponse>> AddRecipients(Guid id, RecipientRequest request)
        => ToActionResult(await _fileService.AddRecipientsAsync(id, CurrentUserId, request));
    
    [HttpPut("{id:guid}/recipients")]
    public async Task<ActionResult<BatchResponse>> ReplaceRecipients(Guid id, RecipientRequest request)
        => ToActionResult(await _fileService.ReplaceRecipientsAsync(id, CurrentUserId, request));
    
    [HttpDelete("{id:guid}/recipients/{recipientId:guid}")]
    public async Task<ActionResult<BatchResponse>> DeleteRecipient(Guid id, Guid recipientId)
        => ToActionResult(await _fileService.RemoveRecipientsAsync(id, recipientId, CurrentUserId));

    [HttpPost("{id:guid}/links")]
    public async Task<ActionResult<CreatedLinkResponse>> CreateLink(Guid id, CreateLinkRequest request)
        => ToActionResult(await _fileService.CreateLinkAsync(id, CurrentUserId, request));

    [HttpGet("{id:guid}/links")]
    public async Task<ActionResult<List<LinkResponse>>> Links(Guid id)
        => ToActionResult(await _fileService.GetLinksAsync(id, CurrentUserId));

    [HttpDelete("{id:guid}/links/{linkId:guid}")]
    public async Task<ActionResult<List<LinkResponse>>> RevokeLink(Guid id, Guid linkId)
        => ToActionResult(await _fileService.RevokeLinkAsync(id, linkId, CurrentUserId));
}
