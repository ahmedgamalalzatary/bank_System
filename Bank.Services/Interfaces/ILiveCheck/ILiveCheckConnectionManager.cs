using System.Diagnostics.CodeAnalysis;
using Bank.Services.Interfaces;

namespace Bank.Services.Interfaces;

/// <summary>
/// SignalR بيعمل instance جديدة من الـ Hub كل استدعاء method، فمش نقدر نخزن
/// حالة (زي اتصال الـ AI المفتوح) جوه الـ Hub نفسه. الحل القياسي: singleton
/// بيمسك الحالة دي مربوطة بـ ConnectionId.
/// </summary>
public class LiveCheckConnectionState
{
    public Guid SessionId { get; set; }
    public Guid UserId { get; set; }
    public Guid? GroupId { get; set; }
    public Guid? CheckFileId { get; set; }
    public string? District { get; set; }
    public string? Street { get; set; }
    public ILiveCheckAiSession AiSession { get; set; } = null!;
    public double? LastLatitude { get; set; }
    public double? LastLongitude { get; set; }
    public CancellationTokenSource ListenCts { get; set; } = new();
    // الـ Task بتاع ListenForDetectionsAsync — عشان عند الإيقاف نستنى آخر نتايج الـ AI قبل ما نقفل.
    public Task ListenTask { get; set; } = Task.CompletedTask;
    // بيتعلّم true لو الـ listen loop فشل وعلّم الجلسة Failed — عشان الإيقاف ميكتبش عليها Completed.
    public bool Failed { get; set; }

    // عدّادات تشخيص خفيفة في الميموري لملخص الجلسة عند الإغلاق.
    public DateTime StartedAt { get; } = DateTime.UtcNow;
    public long ChunksReceived;
    public long TotalAudioBytes;
    public long PlatesSentCount;
    public DateTime? FirstChunkAt { get; set; }
    public DateTime? LastChunkAt { get; set; }
    public DateTime? LastPlateAt { get; set; }
    public volatile bool StopRequested;

    // تشخيص (خطة 2026-12-31): ربط الجلسة بالموبايل والـ AI + اللي الباك إند لاحظه بنفسه.
    public LiveClientInfo? Client { get; set; }
    public string? AiSessionId { get; set; }
    public int Heartbeats;
    public DateTime? LastHeartbeatAt { get; set; }
    public volatile bool HeartbeatMissing;              // الموبايل كان بيبعت نبض ووقف ≥ 15 ثانية
    public volatile bool NoAudioFromPhone;              // الصوت وقف يوصل ≥ 5 ثواني (الـ watchdog)
    public int AudioGaps;
    public double LongestGapSeconds;
    public long ZeroChunks;                             // chunks كلها أصفار (الميكروفون مكتوم)
    public long SlowForwards;                           // إرسال chunk للـ AI أخد أكتر من 500ms
    public long MaxForwardMs;
    public long ForwardErrors;
    public int AiWarnings;
    public int PlatesRepeated;
    public double ZeroSeconds;                          // من إحصائيات الـ AI
    public double LongestZeroSeconds;
    public int ReportsInWindow;                         // حد لرسايل ReportEvent (30 كل 10 ثواني)
    public DateTime ReportWindowStart = DateTime.UtcNow;
    public string? CloseReason { get; set; }
}

public interface ILiveCheckConnectionManager
{
    void Add(string connectionId, LiveCheckConnectionState state);
    LiveCheckConnectionState? Get(string connectionId);
    void Remove(string connectionId);
    bool TryRemove(string connectionId, [NotNullWhen(true)] out LiveCheckConnectionState? state);
    bool RemoveIfSame(string connectionId, LiveCheckConnectionState state);
    // كل الجلسات الشغالة دلوقتي (للـ watchdog: الصوت وقف يوصل / النبض اختفى)
    IReadOnlyList<KeyValuePair<string, LiveCheckConnectionState>> Snapshot();
}
