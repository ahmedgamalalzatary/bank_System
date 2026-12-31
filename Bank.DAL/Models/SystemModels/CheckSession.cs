using Bank.DAL.Models.BaseModels;
using Bank.Shared.Enums;

namespace Bank.DAL.Models.SystemModels;

// ⭐ جديد بالكامل — بتجمّع كل لوحات جلسة تشييك واحدة (زي RecordingSession
// بالظبط، بس من غير صوت متخزن — كله لحظي).
public class CheckSession : BaseEntity
{
    public Guid UserId { get; set; }
    public virtual ApplicationUser User { get; set; } = null!;

    public Guid? GroupId { get; set; }
    public virtual Group? Group { get; set; }

    // Snapshot لملف التشيك النشط وقت بدء الجلسة — نفس فكرة RecordingSession.CheckFileId
    public Guid? CheckFileId { get; set; }
    public virtual CheckFile? CheckFile { get; set; }

    // الحي والشارع واسم المسجل اختياريين في التشييك (عكس صفحة التسجيل).
    public string? District { get; set; }
    public string? Street { get; set; }
    public string ExcelSheetName { get; set; } = null!;
    public string DisplayName { get; set; } = null!;
    public string? RecorderName { get; set; }
    public int TotalPlates { get; set; }
    public SessionStatus Status { get; set; } = SessionStatus.Recording;
    public string? ProcessingError { get; set; }

    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? EndedAt { get; set; }

    // تشخيص الجلسة (خطة 2026-12-31) — بيتملى عند إغلاق الجلسة؛ التفاصيل في live_session_traces.
    public string? ClientSessionId { get; set; }   // من الموبايل (اسم ملف السجل على الموبايل)
    public string? AiSessionId { get; set; }       // sid فولدر الجلسة على سيرفر الـ AI
    public string? ClientApp { get; set; }
    public string? ClientBuild { get; set; }
    public string? DeviceModel { get; set; }
    public long ChunksReceived { get; set; }
    public long AudioBytes { get; set; }
    public double ZeroSeconds { get; set; }        // صوت أصفار بالظبط (الميكروفون مكتوم) حسب الـ AI
    public double LongestZeroSeconds { get; set; }
    public int AudioGaps { get; set; }             // مرات الصوت وقف يوصل من الموبايل ≥ 5 ثواني
    public double LongestGapSeconds { get; set; }
    public int AiWarnings { get; set; }
    public int PlatesRepeated { get; set; }        // لوحة اتقالت تاني في نفس الجلسة (الـ AI مابيبعتهاش)
    public int Heartbeats { get; set; }
    public string? CloseReason { get; set; }

    // حذف ناعم: الجلسة بتختفي عند اليوزر بس بتفضل في الداتابيز للتتبع.
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public virtual ICollection<LiveCheckLog> Logs { get; set; } = new List<LiveCheckLog>();
}
