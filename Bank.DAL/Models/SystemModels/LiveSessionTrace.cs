using Bank.DAL.Models.BaseModels;

namespace Bank.DAL.Models.SystemModels;

// سجل تشخيص لجلسة تشييك لحظي (خطة 2026-12-31): كل اللي حصل في الجلسة من 3 مصادر —
// الموبايل (نبض كل 5 ثواني + أحداث: الميكروفون اتكتم، مكالمة، الخدمة وقفت...)،
// الباك إند (الصوت وقف يوصل، النبض اختفى، اللوحات اللي اتبعتت)، والـ AI (صوت أصفار، توقف، تكرار، إحصائيات).
// بيتمسح بعد 30 يوم (LiveTraceRetentionJob).
public class LiveSessionTrace : BaseEntityLong
{
    public Guid CheckSessionId { get; set; }
    public virtual CheckSession CheckSession { get; set; } = null!;

    public DateTime At { get; set; } = DateTime.UtcNow;
    public string Source { get; set; } = null!;   // app | backend | ai
    public string Kind { get; set; } = null!;     // health, mic_silenced, audio_zero, plate_sent, ...
    public string? Data { get; set; }             // JSON
}
