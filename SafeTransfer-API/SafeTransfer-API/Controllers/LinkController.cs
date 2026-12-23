using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SafeTransfer_API.DTOs;
using SafeTransfer_API.Services;

namespace SafeTransfer_API.Controllers;

[Route("api/links")]
[AllowAnonymous]
public class LinkController : AppControllerBase
{
    private readonly IFileService _fileService;

    public LinkController(IFileService fileService)
    {
        _fileService = fileService;
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<LinkInfoResponse>> Info(Guid id)
        => ToActionResult(await _fileService.GetLinkInfoAsync(id));

    [HttpPost("{id:guid}/open")]
    public async Task<ActionResult<LinkBatchResponse>> Open(Guid id, OpenLinkRequest request, CancellationToken ct)
        => ToActionResult(await _fileService.OpenLinkAsync(id, request, ct));

    [HttpPost("{id:guid}/files/{fileId:guid}/download")]
    public async Task<IActionResult> Download(Guid id, Guid fileId, OpenLinkRequest request, CancellationToken ct)
    {
        var result = await _fileService.DownloadLinkFileAsync(id, fileId, request, ct);
        if (result.Status == ServiceStatus.Ok)
            return File(result.Value!.Content, result.Value.ContentType, result.Value.FileName);
        return ToActionResult(result).Result!;
    }
}
