using Bank.Shared.DTOs;

namespace Bank.Services.Interfaces;

// تشخيص جلسات التشييك اللحظي (خطة 2026-12-31): سجل الموبايل المرفوع + قراءة التتبع الكامل للأدمن.
public interface ILiveDiagnosticsService
{
    // الموبايل بيرفع سجل الجلسة (JSONL، من غير صوت) بعد كل جلسة.
    Task<ApiResponse<bool>> SaveClientLogAsync(Guid sessionId, Guid userId, Stream content, long length, string? fileName,
        CancellationToken cancellationToken = default);

    // كل حاجة عن جلسة (حتى المحذوفة حذف ناعم): الجلسة، لوحاتها، صفوف التتبع، سجلات الموبايل.
    Task<ApiResponse<object>> GetTraceAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task<(Stream Content, string FileName)?> OpenClientLogAsync(Guid sessionId, long traceId, CancellationToken cancellationToken = default);
}
