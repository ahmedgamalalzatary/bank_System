using System.Text.Json;
using Bank.DAL.Context;
using Bank.DAL.Models.SystemModels;
using Bank.Services.Interfaces;
using Bank.Shared.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Bank.Services.Implementations;

public class LiveDiagnosticsService : ILiveDiagnosticsService
{
    public const string ClientLogFolder = "live-client-logs";
    public const string ClientLogKind = "client_log";
    public const long MaxClientLogBytes = 5 * 1024 * 1024;

    private readonly AppDbContext _db;
    private readonly IFileStorageService _storage;
    private readonly ILogger<LiveDiagnosticsService> _logger;

    public LiveDiagnosticsService(AppDbContext db, IFileStorageService storage, ILogger<LiveDiagnosticsService> logger)
    {
        _db = db;
        _storage = storage;
        _logger = logger;
    }

    public async Task<ApiResponse<bool>> SaveClientLogAsync(Guid sessionId, Guid userId, Stream content, long length,
        string? fileName, CancellationToken cancellationToken = default)
    {
        if (length <= 0) return ApiResponse<bool>.Fail("الملف فاضي.", null, 400);
        if (length > MaxClientLogBytes) return ApiResponse<bool>.Fail("الملف كبير جدًا.", null, 413);

        // الجلسة بتاعة اليوزر نفسه — حتى لو حذفها (حذف ناعم) السجل لسه مفيد
        var owns = await _db.CheckSessions.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(s => s.Id == sessionId && s.UserId == userId, cancellationToken);
        if (!owns) return ApiResponse<bool>.Fail("التشييك غير موجود.", null, 404);

        var path = await _storage.SaveAsync(content, "client-log.jsonl", $"{ClientLogFolder}/{DateTime.UtcNow:yyyy-MM}", cancellationToken);

        _db.LiveSessionTraces.Add(new LiveSessionTrace
        {
            CheckSessionId = sessionId,
            At = DateTime.UtcNow,
            Source = "app",
            Kind = ClientLogKind,
            Data = JsonSerializer.Serialize(new { path, bytes = length, name = fileName?.Length > 120 ? fileName[..120] : fileName })
        });
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("[LiveCheck] Client log stored: Session={SessionId} User={UserId} Bytes={Bytes}", sessionId, userId, length);
        return ApiResponse<bool>.SuccessResponse(true);
    }

    public async Task<ApiResponse<object>> GetTraceAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var session = await _db.CheckSessions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.Id == sessionId)
            .Select(s => new
            {
                s.Id, s.UserId, UserEmail = s.User.Email, s.GroupId, s.CheckFileId, s.DisplayName, s.Status, s.ProcessingError,
                s.StartedAt, s.EndedAt, s.TotalPlates, s.ClientSessionId, s.AiSessionId, s.ClientApp, s.ClientBuild,
                s.DeviceModel, s.ChunksReceived, s.AudioBytes, s.ZeroSeconds, s.LongestZeroSeconds, s.AudioGaps,
                s.LongestGapSeconds, s.AiWarnings, s.PlatesRepeated, s.Heartbeats, s.CloseReason, s.DeletedAt, s.DeletedBy
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (session is null) return ApiResponse<object>.Fail("الجلسة غير موجودة.", null, 404);

        var plates = await _db.LiveCheckLogs.IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.CheckSessionId == sessionId)
            .OrderBy(l => l.CheckedAt)
            .Select(l => new { l.Id, l.NormalizedPlate, l.RawPlate, l.IsMatched, l.VehicleType, l.CheckedAt, l.DeletedAt, l.DeletedBy })
            .ToListAsync(cancellationToken);

        var traces = await _db.LiveSessionTraces.AsNoTracking()
            .Where(t => t.CheckSessionId == sessionId)
            .OrderBy(t => t.At).ThenBy(t => t.Id)
            .Select(t => new { t.Id, t.At, t.Source, t.Kind, t.Data })
            .ToListAsync(cancellationToken);

        return ApiResponse<object>.SuccessResponse(new { session, plates, traces });
    }

    public async Task<(Stream Content, string FileName)?> OpenClientLogAsync(Guid sessionId, long traceId,
        CancellationToken cancellationToken = default)
    {
        var data = await _db.LiveSessionTraces.AsNoTracking()
            .Where(t => t.Id == traceId && t.CheckSessionId == sessionId && t.Kind == ClientLogKind)
            .Select(t => t.Data)
            .FirstOrDefaultAsync(cancellationToken);
        var path = ClientLogPath(data);
        if (path is null) return null;
        return (await _storage.OpenReadAsync(path, cancellationToken), $"live-{sessionId:N}-{traceId}.jsonl");
    }

    public static string? ClientLogPath(string? data)
    {
        if (string.IsNullOrEmpty(data)) return null;
        try
        {
            using var doc = JsonDocument.Parse(data);
            return doc.RootElement.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String
                && p.GetString()!.StartsWith(ClientLogFolder + "/") && !p.GetString()!.Contains("..")
                ? p.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
