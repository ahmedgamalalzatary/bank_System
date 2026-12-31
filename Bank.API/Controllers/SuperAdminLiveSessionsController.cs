using Bank.Services.Interfaces;
using Bank.Shared.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Bank.API.Controllers;

// تتبع جلسات التشييك اللحظي للسوبر أدمن (خطة 2026-12-31): الجلسة (حتى المحذوفة)، لوحاتها،
// وكل صفوف التشخيص من الموبايل والباك إند والـ AI، وسجلات الموبايل المرفوعة.
[ApiController]
[Route("api/super-admin/live-sessions")]
[Authorize(Roles = "SuperAdmin")]
public class SuperAdminLiveSessionsController : ControllerBase
{
    private readonly ILiveDiagnosticsService _diagnostics;

    public SuperAdminLiveSessionsController(ILiveDiagnosticsService diagnostics)
    {
        _diagnostics = diagnostics;
    }

    [HttpGet("{sessionId:guid}/trace")]
    [ProducesResponseType(typeof(ApiResponse<object>), 200)]
    [ProducesResponseType(typeof(ApiResponse<object>), 404)]
    public async Task<IActionResult> GetTrace(Guid sessionId, CancellationToken cancellationToken)
    {
        var result = await _diagnostics.GetTraceAsync(sessionId, cancellationToken);
        return StatusCode(result.StatusCode, result);
    }

    [HttpGet("{sessionId:guid}/client-logs/{traceId:long}")]
    public async Task<IActionResult> GetClientLog(Guid sessionId, long traceId, CancellationToken cancellationToken)
    {
        var file = await _diagnostics.OpenClientLogAsync(sessionId, traceId, cancellationToken);
        if (file is null) return NotFound();
        return File(file.Value.Content, "application/x-ndjson", file.Value.FileName);
    }
}
