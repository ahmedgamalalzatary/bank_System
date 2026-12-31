namespace Bank.Services.Interfaces;

// ملخص تشخيص جلسة تشييك لحظي، بيتحفظ في check_sessions عند الإغلاق (خطة 2026-12-31).
public record LiveSessionDiagnostics(
    string? ClientSessionId,
    string? AiSessionId,
    string? ClientApp,
    string? ClientBuild,
    string? DeviceModel,
    long ChunksReceived,
    long AudioBytes,
    double ZeroSeconds,
    double LongestZeroSeconds,
    int AudioGaps,
    double LongestGapSeconds,
    int AiWarnings,
    int PlatesRepeated,
    int Heartbeats,
    string? CloseReason);

// بيانات الموبايل اللي بتتبعت مع StartSessionWithClient (وبتروح للـ AI كـ query params).
public record LiveClientInfo(string? ClientSessionId, string? App, string? Build, string? Device);
