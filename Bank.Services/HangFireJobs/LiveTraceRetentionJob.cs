using Bank.DAL.Context;
using Bank.Services.Implementations;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Bank.Services.HangFireJobs;

// تتبع جلسات التشييك اللحظي بيتمسح بعد 30 يوم (صاحب المشروع 2026-12-31)، ومعاه سجلات الموبايل المرفوعة.
// الجلسات المحذوفة حذف ناعم نفسها بتفضل (القرار: "مخفية بس محفوظة").
public class LiveTraceRetentionJob
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    private const int Batch = 5000;

    private readonly AppDbContext _db;
    private readonly IFileStorageService _storage;
    private readonly ILogger<LiveTraceRetentionJob> _logger;

    public LiveTraceRetentionJob(AppDbContext db, IFileStorageService storage, ILogger<LiveTraceRetentionJob> logger)
    {
        _db = db;
        _storage = storage;
        _logger = logger;
    }

    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task RunAsync(CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow - KeepFor;

        var logs = await _db.LiveSessionTraces.AsNoTracking()
            .Where(t => t.At < cutoff && t.Kind == LiveDiagnosticsService.ClientLogKind)
            .Select(t => t.Data)
            .ToListAsync(ct);
        var files = 0;
        foreach (var path in logs.Select(LiveDiagnosticsService.ClientLogPath).Where(p => p is not null))
        {
            try
            {
                await _storage.DeleteAsync(path!, ct);
                files++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[LiveTrace] could not delete client log {Path}", path);
            }
        }

        long rows = 0;
        while (true)
        {
            var ids = await _db.LiveSessionTraces.AsNoTracking()
                .Where(t => t.At < cutoff).OrderBy(t => t.Id).Select(t => t.Id).Take(Batch).ToListAsync(ct);
            if (ids.Count == 0) break;
            rows += await _db.LiveSessionTraces.Where(t => ids.Contains(t.Id)).ExecuteDeleteAsync(ct);
        }

        _logger.LogInformation("[LiveTrace] retention: deleted {Rows} trace rows and {Files} client logs older than {Cutoff:u}",
            rows, files, cutoff);
    }
}
