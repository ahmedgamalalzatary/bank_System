namespace Bank.Services.Interfaces.ILiveCheck;

// أحداث خام جاية من اتصال الـ AI (WebSocket) — نوع واحد لكل شكل رسالة. ده
// مختلف عن AiPlateDetectedEvent الموجود أصلًا واللي بيستخدمه ProcessDetectionAsync
// والتشييك اليدوي؛ ده بالذات بيُستخدم جوه WebSocketLiveCheckAiSession/LiveCheckHub بس،
// وبيتحوّل لـ AiPlateDetectedEvent قبل ما يوصل للـ Service في حالة الاكتشاف العادي.
public abstract record AiPlateEvent(int TimestampMs);

public sealed record PlateDetectedEvent(
    string PlateNumber,
    string? VehicleType,
    int TimestampMs) : AiPlateEvent(TimestampMs);

public sealed record PlateCorrectionEvent(
    string NewPlateNumber,
    string? VehicleType,
    int TimestampMs) : AiPlateEvent(TimestampMs);

public sealed record PlateReplacementEvent(
    string OldPlateNumber,
    string NewPlateNumber,
    string? VehicleType,
    int TimestampMs) : AiPlateEvent(TimestampMs);

// رسايل تشخيص من الـ AI (خطة 2026-12-31) — مش لوحات: session_info, warning, plate_repeat, stats, error.
// Json = الرسالة زي ما وصلت (بتتحفظ في live_session_traces).
public sealed record AiDiagnosticEvent(
    string Type,
    string? Code,
    string? Sid,
    string? Plate,
    double? Seconds,
    int? SinceMs,
    string Json,
    int TimestampMs) : AiPlateEvent(TimestampMs);
