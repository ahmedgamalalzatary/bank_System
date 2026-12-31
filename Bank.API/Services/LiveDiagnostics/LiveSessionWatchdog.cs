using Bank.API.Hubs;
using Bank.Services.Interfaces;
using Microsoft.AspNetCore.SignalR;

namespace Bank.API.Services.LiveDiagnostics;

public static class LiveDiagnosticsLimits
{
    public const double GapSeconds = 5.0;      // فجوة وصول صوت بتتعد في check_sessions.audio_gaps
    public const long SlowForwardMs = 500;     // إرسال chunk للـ AI أبطأ من كده بيتسجّل
}

/// <summary>
/// كل ثانية بيبص على كل جلسات التشييك الشغالة (خطة 2026-12-31) — حاجات مينفعش تتشاف من جوه
/// SendAudioChunk لأنها بتحصل لما مفيش حاجة بتوصل:
///  - الصوت وقف يوصل من الموبايل ≥ 5 ثواني → صف تشخيص + LiveWarning (no_audio_from_phone) للموبايل.
///    ده بيغطي الموبايل القديم (Flutter) كمان، لأنه مش محتاج أي حاجة من الموبايل.
///  - الموبايل كان بيبعت نبض (ReportHealth) ووقف ≥ 15 ثانية → صف تشخيص (التطبيق اتقفل / اتجمّد / الخدمة اتقتلت).
/// </summary>
public sealed class LiveSessionWatchdog : BackgroundService
{
    public static readonly TimeSpan NoAudioAfter = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan HeartbeatMissingAfter = TimeSpan.FromSeconds(15);

    private readonly ILiveCheckConnectionManager _connections;
    private readonly ILiveTraceWriter _trace;
    private readonly IHubContext<LiveCheckHub> _hub;
    private readonly ILogger<LiveSessionWatchdog> _logger;

    public LiveSessionWatchdog(ILiveCheckConnectionManager connections, ILiveTraceWriter trace,
        IHubContext<LiveCheckHub> hub, ILogger<LiveSessionWatchdog> logger)
    {
        _connections = connections;
        _trace = trace;
        _hub = hub;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await CheckAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[LiveCheck] watchdog pass failed");
            }
        }
    }

    private async Task CheckAsync()
    {
        var now = DateTime.UtcNow;
        foreach (var (connectionId, state) in _connections.Snapshot())
        {
            if (state.StopRequested) continue;

            var lastAudio = state.LastChunkAt;
            if (lastAudio.HasValue && !state.NoAudioFromPhone && now - lastAudio.Value >= NoAudioAfter)
            {
                state.NoAudioFromPhone = true;
                var seconds = Math.Round((now - lastAudio.Value).TotalSeconds, 1);
                _trace.Write(state.SessionId, "backend", "no_audio_from_phone",
                    new { lastChunkAt = lastAudio.Value, seconds, chunks = state.ChunksReceived });
                _logger.LogWarning("[LiveCheck] No audio from phone for {Seconds}s: Session={SessionId} Conn={ConnId}",
                    seconds, state.SessionId, connectionId);
                await LiveCheckHub.SendWarningAsync(_hub.Clients.Client(connectionId), "no_audio_from_phone", "backend", null, seconds);
            }

            var lastBeat = state.LastHeartbeatAt;
            if (lastBeat.HasValue && !state.HeartbeatMissing && now - lastBeat.Value >= HeartbeatMissingAfter)
            {
                state.HeartbeatMissing = true;
                var seconds = Math.Round((now - lastBeat.Value).TotalSeconds, 1);
                _trace.Write(state.SessionId, "backend", "heartbeat_missing",
                    new { lastHeartbeatAt = lastBeat.Value, seconds, heartbeats = state.Heartbeats, lastChunkAt = lastAudio });
                _logger.LogWarning("[LiveCheck] Phone heartbeat missing for {Seconds}s: Session={SessionId} Conn={ConnId}",
                    seconds, state.SessionId, connectionId);
            }
        }
    }
}
