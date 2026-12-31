using System.Security.Claims;
using Bank.Services.Interfaces;
using Bank.Services.Interfaces.ILiveCheck;
using Bank.API.Services.LiveDiagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bank.API.Hubs;

/// <summary>
/// كل اتصال Flutter بيعمله هنا بيمر بالمراحل: StartSession → SendAudioChunk*
/// (وUpdateLocation* بالتوازي) → StopSession (أو انقطاع مفاجئ بيتعامل معاه OnDisconnectedAsync).
///
/// ملحوظة أداء/تصميم مهمة: SignalR بيعمل instance جديدة من الكلاس ده لكل
/// استدعاء method، فمينفعش نخزّن حالة (زي اتصال الـ AI المفتوح) كـ instance
/// field عادي — عشان كده استخدمنا ILiveCheckConnectionManager (singleton)
/// بيمسك الحالة دي مربوطة بـ Context.ConnectionId.
/// </summary>
[Authorize]
public class LiveCheckHub : Hub
{
    private readonly ILiveCheckSessionService _sessionService;
    private readonly ILiveCheckAiConnector _aiConnector;
    private readonly ILiveCheckConnectionManager _connections;
    private readonly IPermissionService _permissions;
    private readonly IHubContext<LiveCheckHub> _hubContext;
    private readonly ILogger<LiveCheckHub> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILiveTraceWriter _trace;

    private static readonly TimeSpan AiStopTimeout = TimeSpan.FromSeconds(5);
    private const string SessionNotActiveEvent = "SessionNotActive";
    private const string SessionNotActiveSentKey = "SessionNotActiveSent";

    // تشخيص (خطة 2026-12-31)
    public const string LiveWarningEvent = "LiveWarning";
    private const int MaxReportChars = 8 * 1024;
    private const int MaxReportsPerWindow = 30;              // ReportEvent: 30 كل 10 ثواني لكل اتصال
    private static readonly TimeSpan ReportWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MinHeartbeatGap = TimeSpan.FromMilliseconds(900);
    private static readonly System.Text.RegularExpressions.Regex KindPattern = new("^[a-z][a-z0-9_]{0,39}$");

    // نصوص التحذير للمستخدم (صاحب المشروع وافق عليها 2026-12-31). الموبايل الجديد بيختار النص بنفسه
    // حسب اللي شايفه (مكتوم / مكالمة / ميكروفون بلوتوث)؛ ده نص افتراضي للأكواد اللي ليها نص.
    private static readonly Dictionary<string, string> WarningTexts = new()
    {
        ["audio_zero"] = "الميكروفون مستخدم من تطبيق آخر أو مكالمة",
    };

    public LiveCheckHub(
        ILiveCheckSessionService sessionService, ILiveCheckAiConnector aiConnector,
        ILiveCheckConnectionManager connections, IPermissionService permissions,
        IHubContext<LiveCheckHub> hubContext, ILogger<LiveCheckHub> logger,
        IServiceScopeFactory scopeFactory, ILiveTraceWriter trace)
    {
        _sessionService = sessionService;
        _aiConnector = aiConnector;
        _connections = connections;
        _permissions = permissions;
        _hubContext = hubContext;
        _logger = logger;
        _scopeFactory = scopeFactory;
        _trace = trace;
    }

    public static Task SendWarningAsync(IClientProxy client, string code, string source, int? sinceMs, double? seconds) =>
        client.SendAsync(LiveWarningEvent, new
        {
            code,
            message = WarningTexts.GetValueOrDefault(code),
            source,
            sinceMs,
            seconds
        });

    public override async Task OnConnectedAsync()
    {
        var userId = GetUserId();
        if (!await _permissions.CanCheckAsync(userId, Context.ConnectionAborted))
        {
            _logger.LogWarning("[LiveCheck] Connection rejected (no permission): User={UserId} Conn={ConnId}", userId, Context.ConnectionId);
            throw new HubException("ليس لديك صلاحية التشييك.");
        }

        _logger.LogInformation("[LiveCheck] Connected: User={UserId} Conn={ConnId}", userId, Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    // اسم المسجل والحي والشارع اختياريين — الموبايل يقدر يبعت null أو "".
    public Task StartSession(string? recorderName, string? district, string? street, string? excelSheetName) =>
        StartSessionCoreAsync(recorderName, district, street, excelSheetName, null, null);

    // الموبايل الجديد (خطة 2026-12-31): نفس StartSession + بيانات الموبايل (JSON):
    // {"clientSessionId","app","build","device", ...باقي client_info}. ميثود جديدة عشان الموبايل القديم
    // (اللي بيبعت 4 arguments بس) يفضل شغال — SignalR بيرفض الاستدعاء لو عدد الـ arguments مختلف.
    public Task StartSessionWithClient(string? recorderName, string? district, string? street, string? excelSheetName, string? clientJson)
    {
        LiveClientInfo? client = null;
        if (!string.IsNullOrWhiteSpace(clientJson) && clientJson.Length <= MaxReportChars)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(clientJson);
                var root = doc.RootElement;
                string? Str(string name) =>
                    root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty(name, out var v)
                        && v.ValueKind == System.Text.Json.JsonValueKind.String ? Cut(v.GetString(), 120) : null;
                client = new LiveClientInfo(Str("clientSessionId"), Str("app"), Str("build"), Str("device"));
            }
            catch (System.Text.Json.JsonException)
            {
                _logger.LogWarning("[LiveCheck] StartSessionWithClient: bad client JSON, ignored: Conn={ConnId}", Context.ConnectionId);
            }
        }
        return StartSessionCoreAsync(recorderName, district, street, excelSheetName, client, clientJson);
    }

    private static string? Cut(string? value, int max) => value is null ? null : value.Length > max ? value[..max] : value;

    private async Task StartSessionCoreAsync(string? recorderName, string? district, string? street, string? excelSheetName,
        LiveClientInfo? client, string? clientJson)
    {
        var userId = GetUserId();
        if (!await _permissions.CanCheckAsync(userId, Context.ConnectionAborted))
            throw new HubException("ليس لديك صلاحية التشييك.");

        // لو فيه جلسة قديمة لسه مفتوحة على نفس الاتصال (مثلاً Start اتنادت من غير Stop)، نقفلها بنظافة الأول
        if (_connections.TryRemove(Context.ConnectionId, out var existingState) && existingState is not null)
        {
            _logger.LogWarning(
                "[LiveCheck] Connection {ConnId} called StartSession while Session={SessionId} was still active — finalizing old session first",
                Context.ConnectionId, existingState.SessionId);
            existingState.StopRequested = true;
            await FinalizeSessionAsync(Context.ConnectionId, existingState, closeReason: "ReplacedByNewStartSession");
        }

        Guid? createdSessionId = null;
        ILiveCheckAiSession? aiSession = null;
        LiveCheckConnectionState? state = null;
        try
        {
            var (session, checkFileId) = await _sessionService.CreateSessionAsync(userId, recorderName, district, street, excelSheetName);
            createdSessionId = session.Id;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            aiSession = await _aiConnector.StartSessionAsync(session.Id, Context.ConnectionAborted, userId, client);
            sw.Stop();

            _logger.LogInformation(
                "[LiveCheck] Session started: Session={SessionId} User={UserId} Conn={ConnId} CheckFile={CheckFileId} AiConnectMs={Ms} " +
                "ClientSession={ClientSessionId} App={App} Build={Build} Device={Device}",
                session.Id, userId, Context.ConnectionId, checkFileId, sw.ElapsedMilliseconds,
                client?.ClientSessionId, client?.App, client?.Build, client?.Device);

            state = new LiveCheckConnectionState
            {
                SessionId = session.Id,
                UserId = userId,
                GroupId = session.GroupId,
                CheckFileId = checkFileId,
                District = session.District,
                Street = session.Street,
                AiSession = aiSession,
                Client = client
            };

            _trace.Write(session.Id, "backend", "session_start", new
            {
                conn = Context.ConnectionId,
                userId,
                checkFileId,
                aiConnectMs = sw.ElapsedMilliseconds,
                transport = Context.Features.Get<Microsoft.AspNetCore.Http.Connections.Features.IHttpTransportFeature>()?.TransportType.ToString(),
                userAgent = Cut(Context.GetHttpContext()?.Request.Headers.UserAgent.ToString(), 200),
                newClient = client is not null
            });
            if (clientJson is not null) _trace.WriteJson(session.Id, "app", "client_info", clientJson);

            _connections.Add(Context.ConnectionId, state);
            Context.Items.Remove(SessionNotActiveSentKey);
            state.ListenTask = ListenForDetectionsAsync(Context.ConnectionId, state);

            await Clients.Caller.SendAsync("SessionStarted", new
            {
                sessionId = session.Id,
                displayName = session.DisplayName,
                recorderName = session.RecorderName,
                District = session.District,
                Street = session.Street
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[LiveCheck] Failed to start session for User={UserId} Conn={ConnId} Session={SessionId}", userId, Context.ConnectionId, createdSessionId);

            if (createdSessionId.HasValue)
            {
                try
                {
                    await _sessionService.MarkSessionFailedAsync(
                        createdSessionId.Value,
                        "تعذّر الاتصال بخدمة الـ AI أثناء بدء الجلسة.",
                        CancellationToken.None);
                }
                catch (Exception rollbackEx)
                {
                    _logger.LogError(rollbackEx, "[LiveCheck] Failed to rollback/clean up Session={SessionId}", createdSessionId.Value);
                }
            }

            if (state is not null && _connections.RemoveIfSame(Context.ConnectionId, state))
            {
                state.Failed = true;
                state.StopRequested = true;
                await FinalizeSessionAsync(Context.ConnectionId, state, closeReason: "StartSessionFailed");
            }
            else if (state is null && aiSession is not null)
            {
                await aiSession.DisposeAsync();
            }

            try
            {
                await Clients.Caller.SendAsync("Error", new { message = "تعذّر بدء جلسة التشييك." });
            }
            catch (Exception notifyEx)
            {
                _logger.LogDebug(notifyEx, "Failed to notify caller of StartSession error for connection {ConnectionId}", Context.ConnectionId);
            }
        }
    }

    public async Task SendAudioChunk(byte[] chunk)
    {
        var state = _connections.Get(Context.ConnectionId);
        if (state is null)
        {
            if (!Context.Items.ContainsKey(SessionNotActiveSentKey))
            {
                Context.Items[SessionNotActiveSentKey] = true;
                _logger.LogWarning(
                    "[LiveCheck] Audio received with NO active session (likely silent reconnect): Conn={ConnId} Bytes={Bytes}",
                    Context.ConnectionId, chunk?.Length ?? 0);

                await Clients.Caller.SendAsync(SessionNotActiveEvent, new
                {
                    message = "انتهت جلسة التشييك أو انقطع الاتصال، يرجى إعادة البدء."
                });
            }
            return;
        }

        if (chunk is null || chunk.Length == 0) return;

        var count = Interlocked.Increment(ref state.ChunksReceived);
        Interlocked.Add(ref state.TotalAudioBytes, chunk.Length);
        var now = DateTime.UtcNow;
        var previous = state.LastChunkAt;
        state.LastChunkAt = now;

        if (count == 1)
        {
            state.FirstChunkAt = now;
            _logger.LogInformation(
                "[LiveCheck] First audio chunk received: Session={SessionId} Conn={ConnId} Bytes={Bytes}",
                state.SessionId, Context.ConnectionId, chunk.Length);
        }

        // تشخيص (خطة 2026-12-31): فجوة وصول الصوت، chunks كلها أصفار (ميكروفون مكتوم)
        if (previous.HasValue)
        {
            var gap = (now - previous.Value).TotalSeconds;
            if (gap >= LiveDiagnosticsLimits.GapSeconds)
            {
                Interlocked.Increment(ref state.AudioGaps);
                if (gap > state.LongestGapSeconds) state.LongestGapSeconds = Math.Round(gap, 1);
            }
        }
        if (state.NoAudioFromPhone)
        {
            state.NoAudioFromPhone = false;
            var gap = previous.HasValue ? Math.Round((now - previous.Value).TotalSeconds, 1) : 0;
            _trace.Write(state.SessionId, "backend", "phone_audio_resumed", new { gapSeconds = gap, chunk = count });
            await SendWarningAsync(Clients.Caller, "phone_audio_resumed", "backend", null, gap);
        }
        if (chunk.AsSpan().IndexOfAnyExcept((byte)0) < 0) Interlocked.Increment(ref state.ZeroChunks);

        var forward = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await state.AiSession.SendAudioChunkAsync(chunk, Context.ConnectionAborted);
        }
        catch (Exception ex)
        {
            var errors = Interlocked.Increment(ref state.ForwardErrors);
            if (errors <= 3)
                _trace.Write(state.SessionId, "backend", "forward_failed", new { chunk = count, error = ex.GetType().Name, ex.Message });
            _logger.LogError(ex,
                "[LiveCheck] Failed forwarding audio chunk #{ChunkNo} ({Bytes}B): Session={SessionId} Conn={ConnId}",
                count, chunk.Length, state.SessionId, Context.ConnectionId);
        }
        forward.Stop();
        var ms = forward.ElapsedMilliseconds;
        if (ms > state.MaxForwardMs) state.MaxForwardMs = ms;
        if (ms >= LiveDiagnosticsLimits.SlowForwardMs)
        {
            var slow = Interlocked.Increment(ref state.SlowForwards);
            if (slow <= 5 || slow % 50 == 0)
                _trace.Write(state.SessionId, "backend", "slow_forward", new { chunk = count, ms, slow });
        }
    }

    // نبض الموبايل كل 5 ثواني (خطة 2026-12-31): حالة الميكروفون/التطبيق/البطارية/الشبكة + عدادات الصوت.
    public Task ReportHealth(string json)
    {
        var state = _connections.Get(Context.ConnectionId);
        if (state is null || string.IsNullOrEmpty(json) || json.Length > MaxReportChars) return Task.CompletedTask;

        var now = DateTime.UtcNow;
        if (state.LastHeartbeatAt.HasValue && now - state.LastHeartbeatAt.Value < MinHeartbeatGap) return Task.CompletedTask;
        var missing = state.HeartbeatMissing;
        var gap = state.LastHeartbeatAt.HasValue ? Math.Round((now - state.LastHeartbeatAt.Value).TotalSeconds, 1) : 0;
        state.LastHeartbeatAt = now;
        state.HeartbeatMissing = false;
        Interlocked.Increment(ref state.Heartbeats);

        if (missing) _trace.Write(state.SessionId, "backend", "heartbeat_back", new { gapSeconds = gap });
        _trace.WriteJson(state.SessionId, "app", "health", json, now);
        return Task.CompletedTask;
    }

    // حدث من الموبايل أول ما يحصل (mic_silenced، audio_mode، service_stopped، plate_shown ...).
    public Task ReportEvent(string kind, string json)
    {
        var state = _connections.Get(Context.ConnectionId);
        if (state is null || string.IsNullOrEmpty(kind) || !KindPattern.IsMatch(kind)) return Task.CompletedTask;
        if (json is not null && json.Length > MaxReportChars) return Task.CompletedTask;

        var now = DateTime.UtcNow;
        if (now - state.ReportWindowStart > ReportWindow)
        {
            state.ReportWindowStart = now;
            state.ReportsInWindow = 0;
        }
        var n = Interlocked.Increment(ref state.ReportsInWindow);
        if (n > MaxReportsPerWindow)
        {
            if (n == MaxReportsPerWindow + 1)
                _trace.Write(state.SessionId, "backend", "report_rate_limited", new { window = ReportWindow.TotalSeconds });
            return Task.CompletedTask;
        }

        _trace.WriteJson(state.SessionId, "app", kind, json, now);
        return Task.CompletedTask;
    }

    public Task UpdateLocation(double latitude, double longitude)
    {
        var state = _connections.Get(Context.ConnectionId);
        if (state is not null)
        {
            state.LastLatitude = latitude;
            state.LastLongitude = longitude;
        }
        return Task.CompletedTask;
    }

    public async Task StopSession()
    {
        // سحب ذرّي: لو اتسحبت هنا، OnDisconnectedAsync مش هيلاقيها، وأي SendAudioChunk بعدها هتتجاهل بهدوء
        if (!_connections.TryRemove(Context.ConnectionId, out var state) || state is null)
        {
            _logger.LogWarning("[LiveCheck] StopSession called but no active session found: Conn={ConnId}", Context.ConnectionId);
            return;
        }

        state.StopRequested = true;
        Context.Items[SessionNotActiveSentKey] = true;

        await FinalizeSessionAsync(Context.ConnectionId, state, closeReason: "ClientStopSession");
        await Clients.Caller.SendAsync("SessionStopped", new { sessionId = state.SessionId });
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var hasActiveSession = _connections.TryRemove(Context.ConnectionId, out var state) && state is not null;

        // لو exception != null يبقى النت رمش أو عدّى الـ ClientTimeout؛ لو null يبقى فلاتر قفل الاتصال بنفسه
        _logger.LogWarning(
            exception,
            "[LiveCheck] Disconnected: Conn={ConnId} HadActiveSession={HasSession} Session={SessionId} Clean={IsClean} Reason={Error}",
            Context.ConnectionId, hasActiveSession, state?.SessionId, exception is null, exception?.Message ?? "ClientClosed");

        if (hasActiveSession)
        {
            state!.StopRequested = true;
            await FinalizeSessionAsync(
                Context.ConnectionId,
                state,
                closeReason: exception is null ? "ClientDisconnectedClean" : "ClientNetworkDrop");
        }

        await base.OnDisconnectedAsync(exception);
    }

    private async Task ListenForDetectionsAsync(string connectionId, LiveCheckConnectionState state)
    {
        try
        {
            await foreach (var plateEvent in state.AiSession.ReadDetectionsAsync(state.ListenCts.Token))
            {
                if (plateEvent is AiDiagnosticEvent diag)
                {
                    await HandleAiDiagnosticAsync(connectionId, state, diag);
                    continue;
                }

                // الـ loop ده عايش طول الجلسة، بعد ما scope الـ StartSession (والـ DbContext بتاعه)
                // اتقفل — فكل حدث بياخد scope جديد بدل _sessionService بتاع الـ Hub.
                using var scope = _scopeFactory.CreateScope();
                var sessionService = scope.ServiceProvider.GetRequiredService<ILiveCheckSessionService>();

                // الـ ٣ أنواع بترجع نفس شكل الـ DTO (LiveCheckPlateResultDto) وبتتبعت
                // كلهم تحت نفس إيفنت "PlateChecked" — الفلاتر بيعمل upsert بالـ Id
                // اللي جوّه النتيجة: Id جديد = صف جديد، Id موجود قبل كده = تحديث لصف
                // ظاهر بالفعل (ده حال الـ correction والـ replacement).
                var result = plateEvent switch
                {
                    PlateDetectedEvent detected => await sessionService.ProcessDetectionAsync(
                        state.SessionId, state.UserId, state.GroupId, state.CheckFileId, state.District, state.Street,
                        state.LastLatitude, state.LastLongitude,
                        new AiPlateDetectedEvent(detected.PlateNumber, detected.VehicleType, detected.TimestampMs),
                        Bank.Shared.Enums.CheckType.Live, CancellationToken.None),

                    PlateCorrectionEvent correction => await sessionService.ProcessCorrectionAsync(
                        state.SessionId, state.CheckFileId, correction.NewPlateNumber, correction.VehicleType, CancellationToken.None),

                    PlateReplacementEvent replacement => await sessionService.ProcessReplacementAsync(
                        state.SessionId, state.CheckFileId, replacement.OldPlateNumber, replacement.NewPlateNumber,
                        replacement.VehicleType, CancellationToken.None),

                    _ => null
                };

                if (result is null)
                {
                    // الـ Service بيسجّل اللوج بنفسه لو رفض الحدث (مثلًا تصحيح وصل
                    // من غير اكتشاف سابق، أو replacement للوحة مش موجودة في الجلسة).
                    continue;
                }

                await _hubContext.Clients.Client(connectionId).SendAsync("PlateChecked", result);
                _trace.Write(state.SessionId, "backend", "plate_sent", new
                {
                    id = result.Id,
                    plate = result.NormalizedPlate,
                    matched = result.IsMatched,
                    aiType = plateEvent.GetType().Name,
                    aiMs = plateEvent.TimestampMs
                });

                var plateCount = Interlocked.Increment(ref state.PlatesSentCount);
                state.LastPlateAt = DateTime.UtcNow;
                if (plateCount == 1)
                {
                    _logger.LogInformation("[LiveCheck] First plate detected: Session={SessionId} Plate={Plate}", state.SessionId, result.NormalizedPlate);
                }
            }

            // لو اللوب خلص واليوزر أصلاً ما عملش Stop ولا فصل نت -> الـ AI هو اللي قفل علينا فجأة!
            if (!state.StopRequested && !state.ListenCts.IsCancellationRequested)
            {
                _logger.LogError(
                    "[LiveCheck] AI closed WebSocket UNEXPECTEDLY mid-session: Session={SessionId} Conn={ConnId} Chunks={Chunks} Plates={Plates}",
                    state.SessionId, connectionId, state.ChunksReceived, state.PlatesSentCount);

                state.Failed = true;
                var removedByListener = _connections.RemoveIfSame(connectionId, state);

                try
                {
                    await _hubContext.Clients.Client(connectionId).SendAsync("AiDisconnected", new
                    {
                        message = "انقطع الاتصال بخدمة التحليل الصوتي، يرجى إعادة البدء."
                    });
                }
                catch (Exception notifyEx)
                {
                    _logger.LogDebug(notifyEx, "[LiveCheck] Failed to notify client of unexpected AI close: Session={SessionId} Conn={ConnId}", state.SessionId, connectionId);
                }

                using var scope = _scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ILiveCheckSessionService>()
                    .MarkSessionFailedAsync(state.SessionId, "سيرفر الـ AI أغلق الاتصال بشكل مفاجئ أثناء الجلسة.", CancellationToken.None);

                if (removedByListener)
                {
                    await state.AiSession.DisposeAsync();
                    state.ListenCts.Dispose();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // متوقع لما StopSession/Disconnect يلغي الـ CancellationToken — مش error حقيقي
        }
        catch (Exception ex) when (state.ListenCts.IsCancellationRequested)
        {
            // الإلغاء ممكن يوصل من الـ DB driver كـ exception تاني غير OperationCanceledException
            _logger.LogWarning(ex, "[LiveCheck] AI listen loop interrupted by stop: Session={SessionId} Conn={ConnId}", state.SessionId, connectionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[LiveCheck] AI listen loop failed: Session={SessionId} Conn={ConnId} Chunks={Chunks} Plates={Plates}",
                state.SessionId, connectionId, state.ChunksReceived, state.PlatesSentCount);
            state.Failed = true;
            var removedByListener = _connections.RemoveIfSame(connectionId, state);

            try
            {
                await _hubContext.Clients.Client(connectionId).SendAsync("AiDisconnected", new { message = ex.Message });
            }
            catch (Exception notifyEx)
            {
                _logger.LogDebug(notifyEx, "[LiveCheck] Failed to notify client of AI error: Session={SessionId} Conn={ConnId}", state.SessionId, connectionId);
            }

            using var scope = _scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ILiveCheckSessionService>()
                .MarkSessionFailedAsync(state.SessionId, ex.Message, CancellationToken.None);

            if (removedByListener)
            {
                await state.AiSession.DisposeAsync();
                state.ListenCts.Dispose();
            }
        }
    }

    // رسايل التشخيص من الـ AI (خطة 2026-12-31): كلها بتتحفظ؛ التحذيرات بتروح للموبايل كـ LiveWarning.
    private async Task HandleAiDiagnosticAsync(string connectionId, LiveCheckConnectionState state, AiDiagnosticEvent diag)
    {
        var kind = diag.Type == "warning" && !string.IsNullOrEmpty(diag.Code) ? diag.Code : diag.Type;
        _trace.WriteJson(state.SessionId, "ai", kind, diag.Json);

        switch (diag.Type)
        {
            case "session_info":
                state.AiSessionId = Cut(diag.Sid, 32);
                _logger.LogInformation("[LiveCheck] AI session: Session={SessionId} AiSid={AiSid}", state.SessionId, state.AiSessionId);
                break;

            case "warning" when !string.IsNullOrEmpty(diag.Code):
                Interlocked.Increment(ref state.AiWarnings);
                if (diag.Code is "audio_zero" or "audio_back" && diag.Seconds > state.LongestZeroSeconds)
                    state.LongestZeroSeconds = diag.Seconds.Value;
                _logger.LogWarning("[LiveCheck] AI warning {Code}: Session={SessionId} SinceMs={SinceMs} Seconds={Seconds}",
                    diag.Code, state.SessionId, diag.SinceMs, diag.Seconds);
                try
                {
                    await SendWarningAsync(_hubContext.Clients.Client(connectionId), diag.Code!, "ai", diag.SinceMs, diag.Seconds);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "[LiveCheck] Failed to send LiveWarning: Session={SessionId}", state.SessionId);
                }
                break;

            case "plate_repeat":
                // صاحب المشروع (2026-12-31): التكرار مايظهرش لليوزر — بيتسجّل بس
                Interlocked.Increment(ref state.PlatesRepeated);
                break;

            case "stats":
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(diag.Json);
                    if (doc.RootElement.TryGetProperty("zero_s", out var z) && z.TryGetDouble(out var zero))
                        state.ZeroSeconds = zero;
                }
                catch (System.Text.Json.JsonException)
                {
                }
                break;
        }
    }

    private async Task FinalizeSessionAsync(string connectionId, LiveCheckConnectionState state, string closeReason = "Unknown")
    {
        state.CloseReason = closeReason;
        var flushTimedOut = false;
        try
        {
            // 1) إرسال stop وانتظار الـ flush بنفس الـ timeout الموحّد
            try
            {
                using var stopCts = new CancellationTokenSource(AiStopTimeout);
                await state.AiSession.SendStopAsync(stopCts.Token);
                if (state.ListenTask is not null)
                    await state.ListenTask.WaitAsync(stopCts.Token);
            }
            catch (OperationCanceledException)
            {
                flushTimedOut = true;
                _logger.LogWarning("[LiveCheck] AI stop flush timed out after {Timeout}: Session={SessionId} Conn={ConnId}", AiStopTimeout, state.SessionId, connectionId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[LiveCheck] Error during AI stop flush: Session={SessionId} Conn={ConnId}", state.SessionId, connectionId);
            }

            // 2) إيقاف اللوب بحد أقصى ثانيتين
            state.ListenCts.Cancel();
            if (state.ListenTask is not null)
            {
                try
                {
                    using var cancelWaitCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await state.ListenTask.WaitAsync(cancelWaitCts.Token);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[LiveCheck] AI listen loop ended with error/timeout: Session={SessionId} Conn={ConnId}", state.SessionId, connectionId);
                }
            }

            // 3) إغلاق الـ WebSocket بـ timeout (بدل CancellationToken.None)
            try
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await state.AiSession.CloseAsync(closeCts.Token);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[LiveCheck] Error closing AI session: Session={SessionId} Conn={ConnId}", state.SessionId, connectionId);
            }

            // 4) تحديث حالة الجلسة في الداتابيز
            if (!state.Failed)
                await _sessionService.CompleteSessionAsync(state.SessionId, CancellationToken.None);

            // 5) ملخص التشخيص (خطة 2026-12-31) — بعد الـ flush عشان آخر إحصائيات الـ AI توصل
            await SaveDiagnosticsAsync(connectionId, state, closeReason, flushTimedOut);
        }
        finally
        {
            _connections.RemoveIfSame(connectionId, state);
            await state.AiSession.DisposeAsync();
            if (state.ListenTask is null || state.ListenTask.IsCompleted)
                state.ListenCts.Dispose();

            var durationSec = (DateTime.UtcNow - state.StartedAt).TotalSeconds;
            var audioKb = state.TotalAudioBytes / 1024.0;
            var sinceLastChunkSec = state.LastChunkAt.HasValue ? (DateTime.UtcNow - state.LastChunkAt.Value).TotalSeconds : -1;
            var sinceLastPlateSec = state.LastPlateAt.HasValue ? (DateTime.UtcNow - state.LastPlateAt.Value).TotalSeconds : -1;

            _logger.LogInformation(
                "[LiveCheck] Session finalized: Session={SessionId} User={UserId} Conn={ConnId} Reason={Reason} " +
                "DurationSec={Duration:F1} Chunks={Chunks} AudioKB={AudioKB:F1} Plates={Plates} " +
                "LastChunkAgoSec={LastChunkAgo:F1} LastPlateAgoSec={LastPlateAgo:F1} FlushTimedOut={TimedOut} Failed={Failed}",
                state.SessionId, state.UserId, connectionId, closeReason,
                durationSec, state.ChunksReceived, audioKb, state.PlatesSentCount,
                sinceLastChunkSec, sinceLastPlateSec, flushTimedOut, state.Failed);
        }
    }

    private async Task SaveDiagnosticsAsync(string connectionId, LiveCheckConnectionState state, string closeReason, bool flushTimedOut)
    {
        var now = DateTime.UtcNow;
        var lastChunkAgo = state.LastChunkAt.HasValue ? Math.Round((now - state.LastChunkAt.Value).TotalSeconds, 1) : (double?)null;
        _trace.Write(state.SessionId, "backend", "session_end", new
        {
            conn = connectionId,
            reason = closeReason,
            failed = state.Failed,
            flushTimedOut,
            durationSec = Math.Round((now - state.StartedAt).TotalSeconds, 1),
            chunks = state.ChunksReceived,
            audioBytes = state.TotalAudioBytes,
            zeroChunks = state.ZeroChunks,
            plates = state.PlatesSentCount,
            repeats = state.PlatesRepeated,
            aiWarnings = state.AiWarnings,
            gaps = state.AudioGaps,
            longestGapSec = state.LongestGapSeconds,
            slowForwards = state.SlowForwards,
            maxForwardMs = state.MaxForwardMs,
            forwardErrors = state.ForwardErrors,
            heartbeats = state.Heartbeats,
            lastChunkAgoSec = lastChunkAgo,
            aiSid = state.AiSessionId
        });

        try
        {
            using var scope = _scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ILiveCheckSessionService>().SaveDiagnosticsAsync(state.SessionId,
                new LiveSessionDiagnostics(
                    state.Client?.ClientSessionId, state.AiSessionId, state.Client?.App, state.Client?.Build, state.Client?.Device,
                    state.ChunksReceived, state.TotalAudioBytes, state.ZeroSeconds, state.LongestZeroSeconds,
                    state.AudioGaps, state.LongestGapSeconds, state.AiWarnings, state.PlatesRepeated, state.Heartbeats,
                    Cut(closeReason, 60)),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[LiveCheck] Failed to save session diagnostics: Session={SessionId}", state.SessionId);
        }
    }

    private Guid GetUserId() => Guid.Parse(Context.User!.FindFirst(ClaimTypes.NameIdentifier)!.Value);
}
