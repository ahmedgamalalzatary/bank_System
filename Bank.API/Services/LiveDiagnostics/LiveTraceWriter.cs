using System.Text.Json;
using System.Threading.Channels;
using Bank.DAL.Context;
using Bank.DAL.Models.SystemModels;

namespace Bank.API.Services.LiveDiagnostics;

/// <summary>
/// سجل تشخيص جلسات التشييك اللحظي (خطة 2026-12-31): الـ Hub بيكتب هنا من غير ما يستنى الداتابيز،
/// وخدمة في الخلفية بتحفظ الصفوف في live_session_traces كل ثانية دفعة واحدة.
/// لو الطابور اتملى (الداتابيز واقفة) بنرمي الجديد ونعدّه — الجلسة نفسها عمرها ما تقف بسبب التشخيص.
/// </summary>
public interface ILiveTraceWriter
{
    void Write(Guid sessionId, string source, string kind, object? data = null, DateTime? at = null);
    void WriteJson(Guid sessionId, string source, string kind, string? json, DateTime? at = null);
}

public sealed class LiveTraceWriter : BackgroundService, ILiveTraceWriter
{
    private const int MaxBatch = 500;
    private const int MaxDataChars = 16_000;
    private readonly Channel<LiveSessionTrace> _channel =
        Channel.CreateBounded<LiveSessionTrace>(new BoundedChannelOptions(50_000) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<LiveTraceWriter> _logger;
    private long _dropped;

    public LiveTraceWriter(IServiceScopeFactory scopeFactory, ILogger<LiveTraceWriter> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public void Write(Guid sessionId, string source, string kind, object? data = null, DateTime? at = null) =>
        Enqueue(sessionId, source, kind, data is null ? null : JsonSerializer.Serialize(data), at);

    public void WriteJson(Guid sessionId, string source, string kind, string? json, DateTime? at = null) =>
        Enqueue(sessionId, source, kind, ValidJson(json), at);

    private void Enqueue(Guid sessionId, string source, string kind, string? json, DateTime? at)
    {
        var row = new LiveSessionTrace
        {
            CheckSessionId = sessionId,
            At = at ?? DateTime.UtcNow,
            Source = source,
            Kind = kind.Length > 40 ? kind[..40] : kind,
            Data = json
        };
        if (!_channel.Writer.TryWrite(row))
        {
            var n = Interlocked.Increment(ref _dropped);
            if (n == 1 || n % 1000 == 0)
                _logger.LogWarning("[LiveTrace] queue full: {Dropped} trace rows dropped", n);
        }
    }

    // jsonb لازم يكون JSON صحيح — أي نص تاني بيتحفظ كـ {"raw": "..."}
    private static string? ValidJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        if (json.Length > MaxDataChars) return JsonSerializer.Serialize(new { raw = json[..MaxDataChars], truncated = true });
        try
        {
            using var _ = JsonDocument.Parse(json);
            return json;
        }
        catch (JsonException)
        {
            return JsonSerializer.Serialize(new { raw = json });
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<LiveSessionTrace>(MaxBatch);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await _channel.Reader.WaitToReadAsync(stoppingToken)) return;
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                // آخر دفعة وقت إيقاف السيرفر
            }

            while (batch.Count < MaxBatch && _channel.Reader.TryRead(out var row)) batch.Add(row);
            if (batch.Count > 0) await SaveAsync(batch);
            batch.Clear();
        }
    }

    private async Task SaveAsync(List<LiveSessionTrace> batch)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.LiveSessionTraces.AddRange(batch);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            // صف واحد بايظ (مثلًا جلسة اتمسحت نهائي مع اليوزر) ميضيّعش الباقي: نحفظهم واحد واحد
            _logger.LogWarning(ex, "[LiveTrace] batch of {Count} failed, saving one by one", batch.Count);
            var failed = 0;
            foreach (var row in batch)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    row.Id = 0;
                    db.LiveSessionTraces.Add(row);
                    await db.SaveChangesAsync(CancellationToken.None);
                }
                catch
                {
                    failed++;
                }
            }
            if (failed > 0) _logger.LogWarning("[LiveTrace] {Failed} trace rows could not be saved", failed);
        }
    }
}
