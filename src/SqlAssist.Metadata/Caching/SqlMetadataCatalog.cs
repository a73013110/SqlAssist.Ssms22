using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using SqlAssist.Core.Completion;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Notifications;
using SqlAssist.Metadata.Formatting;
using SqlAssist.Metadata.Model;
using SqlAssist.Metadata.Querying;

namespace SqlAssist.Metadata.Caching;

/// <summary>
/// 單一「伺服器＋資料庫」的中繼資料快取與分層載入協調者。
/// </summary>
/// <remarks>
/// 分成三層是為了讓第一次按鍵的成本與資料庫大小脫鉤：
/// 第一層只取物件名稱，第二層在使用者選取某個物件時才取欄位與參數，
/// 第三層的定義本文則等到真的要顯示或要展開 ALTER 時才取。
/// </remarks>
public sealed class SqlMetadataCatalog
{
    /// <summary>最多記幾個物件的明細與結構。</summary>
    private const int MaximumCachedObjects = 256;

    /// <summary>載入失敗之後隔多久才願意再試一次。</summary>
    /// <remarks>
    /// 短到使用者修好連線之後不會覺得「怎麼還是沒有」，長到一輪按鍵不會撞第二次。
    /// </remarks>
    private static readonly TimeSpan DefaultFailureBackoff = TimeSpan.FromSeconds(20);

    /// <summary>跨到別台伺服器時的命令逾時，比本機短。</summary>
    /// <remarks>
    /// 延遲與可用性由<b>對方那台伺服器</b>決定，而載入閘是每個目錄一把——等滿本機
    /// 那個逾時只是讓「這一格沒有建議」晚很久才確定下來。配合失敗退避，
    /// 對面不通最多讓使用者等這麼久一次。
    /// </remarks>
    private const int RemoteCommandTimeoutSeconds = 8;

    private readonly SemaphoreSlim _snapshotGate = new(1, 1);
    private readonly object _snapshotLock = new();
    private readonly SqlObjectCache _objects;
    private readonly ISqlConnectionSource _connectionSource;
    private readonly TimeSpan _lifetime;
    private readonly int _commandTimeoutSeconds;
    private readonly TimeSpan _failureBackoff;
    private readonly SqlCatalogQualifier _qualifier;
    private SqlDatabaseSnapshot _snapshot = SqlDatabaseSnapshot.Empty;
    private int _snapshotVersion;

    /// <summary>上一次載入失敗的時刻；沒有失敗過時為 0。</summary>
    private long _failedAtTicks;

    private readonly SemaphoreSlim _systemGate = new(1, 1);

    /// <summary>系統物件；只有真的被問到才載入，見 <see cref="GetSystemObjectsAsync"/>。</summary>
    private IReadOnlyList<SqlObjectInfo>? _systemObjects;

    private readonly SemaphoreSlim _instanceListGate = new(1, 1);

    /// <summary>執行個體名單；只有游標落在那份名單的位置才載入，見 <see cref="GetInstanceListAsync"/>。</summary>
    private readonly Dictionary<CompletionTarget, SqlInstanceListData> _instanceLists = new();

    private readonly SemaphoreSlim _catalogEntityGate = new(1, 1);

    /// <summary>目錄物件的名稱與載入時刻；只有游標落在那一種的名稱格才載入，見 <see cref="GetCatalogEntityNamesAsync"/>。</summary>
    private readonly Dictionary<SqlCatalogEntity, (IReadOnlyList<string> Names, DateTimeOffset LoadedAt)> _catalogEntities = new();

    /// <summary>每一種上一次載入失敗的時刻；退避與第一層同一條規則。</summary>
    private readonly Dictionary<SqlCatalogEntity, long> _catalogEntityFailures = new();

    public SqlMetadataCatalog(
        ISqlConnectionSource connectionSource,
        TimeSpan lifetime,
        int commandTimeoutSeconds = 15,
        TimeSpan? failureBackoff = null,
        SqlCatalogQualifier? qualifier = null)
    {
        _connectionSource = connectionSource ?? throw new ArgumentNullException(nameof(connectionSource));
        _lifetime = lifetime;
        _commandTimeoutSeconds = commandTimeoutSeconds;
        _failureBackoff = failureBackoff ?? DefaultFailureBackoff;
        _qualifier = qualifier ?? SqlCatalogQualifier.Local;
        _objects = new SqlObjectCache(MaximumCachedObjects, _lifetime, _failureBackoff);
    }

    public string CacheKey => _connectionSource.CacheKey;

    /// <summary>
    /// 這份目錄實際使用的連線來源；要換到別的資料庫或別台伺服器時從這裡取。
    /// </summary>
    /// <remarks>
    /// 連線來源的所有權在 <see cref="SqlMetadataCatalogRegistry"/>：同一個快取鍵重複
    /// 建立時多出來的那一份會被釋放，而交出去的呼叫端無從得知留下來的是不是自己那一份。
    /// 因此呼叫端<b>禁止</b>自己留一份來源，一律從手上這份目錄取。
    ///
    /// 自己留的症狀是：使用者先打過 <c>LibArchive.dbo.</c>（建了那個資料庫的目錄），
    /// 再 <c>USE LibArchive</c> 切過去，這一次交出去的來源就是多出來的那一份、當場被
    /// 釋放，而呼叫端手上還握著它——之後每一個限定名稱都以 ObjectDisposedException
    /// 收場，連線沒有變過也就再也不會重建，直到關掉查詢視窗為止。
    /// </remarks>
    public ISqlConnectionSource ConnectionSource => _connectionSource;

    /// <summary>目前已快取的第一層資料；尚未載入時為空快照。呼叫端可用它先畫出清單。</summary>
    public SqlDatabaseSnapshot CachedSnapshot => Volatile.Read(ref _snapshot);

    /// <summary>清空所有層級的快取，下一次查詢會重新讀取資料庫。</summary>
    public void Invalidate()
    {
        // 系統物件沒有有效期，只有這裡會把它丟掉——換連線就是換一台伺服器。
        Volatile.Write(ref _systemObjects, null);

        lock (_catalogEntities)
        {
            _catalogEntities.Clear();
            _catalogEntityFailures.Clear();
        }

        lock (_snapshotLock)
        {
            // 清除期間仍在飛的第一層查詢不得把舊清單寫回來。
            _snapshotVersion++;
            Volatile.Write(ref _snapshot, SqlDatabaseSnapshot.Empty);
            Volatile.Write(ref _failedAtTicks, 0);
        }

        _objects.Clear();
    }

    /// <summary>
    /// 只清掉單一物件的明細與結構。
    /// </summary>
    /// <remarks>
    /// 給自己剛改過那個物件的呼叫端（SQL Dictionary 寫回說明）：知道變的是哪一個，
    /// 沒有理由連整個資料庫的物件清單一起丟掉，那會讓下一次按鍵重新等一輪查詢。
    /// </remarks>
    public void InvalidateObject(int objectId) => _objects.Remove(objectId);

    /// <summary>第一層資料是否仍在有效期內。</summary>
    public bool IsSnapshotFresh => IsFresh(CachedSnapshot);

    /// <summary>
    /// 取得第一層資料。
    /// </summary>
    /// <remarks>
    /// 已有資料但過期時<b>先回傳舊的、同時在背景更新</b>，不讓使用者為了重新整理而等待。
    /// 物件清單過期五分鐘與剛好新增了一張資料表相比，前者的代價遠低於每五分鐘
    /// 就有一次按鍵要等一輪資料庫查詢——而那一輪還會擋在欄位建議的前面。
    /// 只有完全沒有資料時才真的等。
    /// </remarks>
    public async Task<SqlDatabaseSnapshot> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        var cached = CachedSnapshot;

        if (IsFresh(cached))
        {
            NoteCacheHit(NotificationOrigin.Typing, cached.DatabaseName);
            return cached;
        }

        // 剛失敗過就先不試。失敗的結果刻意不進快取（連線恢復之後才不會卡在空的），
        // 而空快照永遠不算新鮮——兩條加起來，連不上的目標會變成「每一次按鍵重開一條
        // 連線去撞同一堵牆」，而每一次都要等滿命令逾時。使用者看到的是打字整個卡住。
        if (IsInFailureBackoff())
        {
            return cached;
        }

        if (!cached.IsEmpty)
        {
            _ = IgnoreFailureAsync(WarmSnapshotAsync());
            return cached;
        }

        // 前景載入永遠是打字打出來的：使用者按了鍵、清單要資料，才會走到這裡。
        return await LoadSnapshotAsync(IsFresh, NotificationOrigin.Typing, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>等到一份 <paramref name="accepts"/> 收得下的第一層；失敗或退避期間交出手上那一份。</summary>
    private async Task<SqlDatabaseSnapshot> LoadSnapshotAsync(
        Func<SqlDatabaseSnapshot, bool> accepts,
        NotificationOrigin origin,
        CancellationToken cancellationToken)
    {
        // 多個查詢視窗同時開啟時，只讓一條執行緒真的去查資料庫。
        await _snapshotGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (accepts(CachedSnapshot) || IsInFailureBackoff())
            {
                return CachedSnapshot;
            }

            var version = Volatile.Read(ref _snapshotVersion);
            return await Task.Run(
                    () => LoadAndPublishSnapshot(cancellationToken, version, origin),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _snapshotGate.Release();
        }
    }

    private void RecordFailure()
    {
        Volatile.Write(ref _failedAtTicks, DateTimeOffset.UtcNow.UtcTicks);
    }

    private bool IsInFailureBackoff()
    {
        var failedAt = Volatile.Read(ref _failedAtTicks);

        return failedAt != 0 &&
               DateTimeOffset.UtcNow.UtcTicks - failedAt < _failureBackoff.Ticks;
    }

    /// <summary>
    /// 跑一次載入；資料庫本身說不行時回傳 null。
    /// </summary>
    /// <remarks>
    /// 連不上、逾時、權限不足、物件剛被砍掉——這一類失敗<b>不可以</b>冒到
    /// Ssms22 的平台邊界。那裡的 <c>SqlAssistPlatformGuard</c> 會把每一次都記成一份
    /// 完整堆疊，而連線斷掉時使用者每開一次建議清單就失敗一次；紀錄檔被灌滿之後，
    /// 真正的程式錯誤就埋在裡面找不到了。降級成「這一輪沒有資料」，
    /// 呼叫端本來就分得出空與有。
    ///
    /// 只接 <see cref="DbException"/>。連線字串寫錯、參數契約違反與其餘任何例外
    /// 都是程式錯誤，該讓它一路浮到邊界去——那正是要留下完整堆疊的那一種。
    ///
    /// 失敗的結果一律不進快取：那會讓連線恢復之後仍然拿到空的。
    /// </remarks>
    /// <param name="operation">
    /// 哪一條查詢。降級之後畫面上分不出「連線斷了」與「這條查詢寫錯了」，
    /// 而紀錄檔裡唯一分得出來的線索就是這個名稱加上伺服器說的那句話；
    /// 送出去的地方見 <see cref="SqlMetadataFailure"/>。
    /// </param>
    /// <param name="origin">
    /// 誰觸發了這一次載入。打字路徑與預載在畫面上的降噪門檻不同，而併進外層工作的
    /// 巢狀查詢沿用外層那一份。
    /// </param>
    /// <param name="subject">物件限定名稱；清單類的查詢沒有單一主體，留空。</param>
    private T? TryLoad<T>(string operation, NotificationOrigin origin, Func<T> load, string subject = "")
        where T : class
    {
        // 三軸明寫：中繼資料查詢一律是 Metadata，等級一律 Info——比 Info 低的只有
        // 快取命中，而那一條根本不查資料庫。標題是常數，主體與來源是既有字串的引用，
        // 因此通知被可見度篩掉時這一段一個字串都不配置。
        using var notification = NotificationCenter.Default.Begin(operation, NotificationKind.Metadata,
            origin, NotificationLevel.Info, subject, source: SourceName, joinParent: true);
        // 遠端跳躍只由最外層那一次說明；巢狀查詢已經併進外層，跟著開會讓同一次載入
        // 冒出好幾列一模一樣的提示。
        using var hop = notification.OwnsItem ? BeginHop(origin) : null;
        try
        {
            return load();
        }
        catch (DbException exception)
        {
            notification.Fail();
            hop?.Degrade();
            // 紀錄檔要分得出「哪一條查詢」加「哪一個物件」，而通知的標題已經不含物件
            // 名稱了。組字串只在真的失敗時付一次，熱路徑一個字串都不配置。
            SqlMetadataFailure.Report(
                subject.Length == 0 ? operation : operation + "：" + subject, exception);
            return null;
        }
        catch (OperationCanceledException)
        {
            notification.Cancel();
            hop?.Cancel();
            throw;
        }
        catch
        {
            // 只標記結果，不改變非資料庫例外原本的傳播契約。
            notification.Fail();
            hop?.Fail();
            throw;
        }
    }

    /// <summary>在執行緒集區上跑 <see cref="TryLoad{T}"/>：開連線與讀資料都是同步的，不能占住呼叫端。</summary>
    private Task<T?> LoadAsync<T>(string operation, NotificationOrigin origin, Func<T> load, string subject, CancellationToken cancellationToken)
        where T : class =>
        Task.Run(() => TryLoad(operation, origin, load, subject), cancellationToken);

    /// <summary>
    /// 快取裡有就回快取；沒有的話同一時間只讓一條執行緒去查，其餘等它查完再看一次快取。
    /// </summary>
    /// <param name="find">看快取；沒有現成的答案時回 null。</param>
    /// <param name="load">真的去查並寫進快取。</param>
    private static async Task<T> GetOrLoadAsync<T>(SemaphoreSlim gate, Func<T?> find, Func<Task<T>> load, CancellationToken cancellationToken)
        where T : class
    {
        if (find() is { } cached)
        {
            return cached;
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            return find() ?? await load().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>畫面上「這一份目錄是從哪裡來的」；不隨焦點更新，也不放路徑或認證。</summary>
    /// <remarks>中繼資料層拿不到編輯器，因此只填得出資料庫這一半，文件那一半留空。</remarks>
    private string SourceName => _qualifier.DatabaseName ?? _connectionSource.DatabaseName;

    /// <summary>
    /// 這一次查詢跳到了別的地方時的說明；就在本機同一個資料庫上時回傳 null。
    /// </summary>
    /// <remarks>
    /// 兩者都慢，而畫面上原本完全看不出來——<c>Context</c> 只有資料庫名，
    /// 跨庫與遠端跳躍看起來與本機查詢一模一樣。連結伺服器用 <c>Notice</c>：
    /// 它慢得使用者一定會發現，而「建議清單怎麼卡住了」這句問題只有這一列答得出來。
    /// </remarks>
    private NotificationScope? BeginHop(NotificationOrigin origin)
    {
        if (_qualifier.ServerName is { } serverName)
        {
            return NotificationCenter.Default.BeginDetached(NotificationCatalog.QueryingLinkedServer,
                NotificationKind.Metadata, origin, NotificationLevel.Notice, serverName, source: SourceName);
        }

        // 換連線的資料庫是跨資料庫的唯一形狀，見 SqlDatabaseScopedConnectionSource。
        return _connectionSource is SqlDatabaseScopedConnectionSource
            ? NotificationCenter.Default.BeginDetached(NotificationCatalog.ConnectingToDatabase,
                NotificationKind.Metadata, origin, NotificationLevel.Info,
                _connectionSource.DatabaseName, source: SourceName)
            : null;
    }

    /// <summary>
    /// 記一次快取命中；只進診斷統計，永不上畫面。
    /// </summary>
    /// <remarks>
    /// <c>Trace</c> 只有詳細度明選「全部」才放行。少了這一條就答不出「哪些動作在重複」
    /// ——畫面上只看得到真的查了資料庫的那幾次，而重複的按鍵大多是命中快取。
    /// </remarks>
    private void NoteCacheHit(NotificationOrigin origin, string subject)
    {
        using (NotificationCenter.Default.Begin(NotificationCatalog.CacheHit, NotificationKind.Metadata,
                   origin, NotificationLevel.Trace, subject, source: SourceName))
        {
        }
    }

    /// <summary>非阻塞地預載第一層；新鮮、退避或已有查詢在途時不另排工作。</summary>
    /// <remarks>回傳本次啟動的工作供平台觀察例外；不等待其他呼叫端已啟動的載入。</remarks>
    public Task WarmSnapshotAsync()
    {
        if (IsSnapshotFresh || IsInFailureBackoff() || !_snapshotGate.Wait(0))
        {
            return Task.CompletedTask;
        }

        // 取得閘之前，另一條前景或預載查詢可能剛好完成。
        if (IsSnapshotFresh || IsInFailureBackoff())
        {
            _snapshotGate.Release();
            return Task.CompletedTask;
        }

        var version = Volatile.Read(ref _snapshotVersion);
        return Task.Run(() =>
        {
            try
            {
                // 沒有人要求的預載；跨不過降噪門檻，但仍然計數與寫診斷。
                LoadAndPublishSnapshot(CancellationToken.None, version, NotificationOrigin.Ambient);
            }
            finally
            {
                _snapshotGate.Release();
            }
        });
    }

    private SqlDatabaseSnapshot LoadAndPublishSnapshot(CancellationToken cancellationToken, int version,
        NotificationOrigin origin)
    {
        var loaded = TryLoad(NotificationCatalog.LoadingObjects, origin, () => LoadSnapshot(cancellationToken));
        lock (_snapshotLock)
        {
            if (_snapshotVersion != version)
            {
                return CachedSnapshot;
            }

            if (loaded is null)
            {
                // 失敗不覆蓋舊快照；預載與前景讀取共用同一份退避。
                RecordFailure();
            }
            else
            {
                // 重新載入的第一層要把系統物件接回去，否則快照一過期，
                // FROM sys.triggers 的欄位就會在下一次背景更新之後安靜地消失。
                Volatile.Write(ref _snapshot, loaded.WithSystemObjects(Volatile.Read(ref _systemObjects)));
                Volatile.Write(ref _failedAtTicks, 0);
            }

            return CachedSnapshot;
        }
    }

    /// <summary>過期的已經先交出去，背景補的那一次沒有等待者；契約錯誤留給下次前景載入重現。</summary>
    private static async Task IgnoreFailureAsync(Task refreshing)
    {
        try
        {
            await refreshing.ConfigureAwait(false);
        }
        catch
        {
        }
    }

    /// <summary>
    /// 取得系統物件；第一次被問到才查資料庫。
    /// </summary>
    /// <remarks>
    /// 刻意不放進第一層快照：這一份光是一個使用者資料庫底下就有一兩千列，
    /// 而它只在使用者打出 <c>sys.</c> 或落在 <c>EXEC </c> 之後才用得到。
    /// 併進去等於每一次開啟查詢視窗都多付兩倍代價，換來的東西九成的時間沒有人要。
    ///
    /// 也刻意<b>不設有效期</b>：系統物件跟著 SQL Server 的版本走，
    /// 不會在一次工作階段中途變動。查一次就用到編輯器關掉為止。
    ///
    /// 查不到時回傳空清單並且<b>不</b>記進快取，與第一層同一條規則：
    /// 連線恢復之後下一次會自然再試一次。
    /// </remarks>
    public Task<IReadOnlyList<SqlObjectInfo>> GetSystemObjectsAsync(CancellationToken cancellationToken)
    {
        return GetOrLoadAsync(_systemGate, () => Volatile.Read(ref _systemObjects), LoadAndStoreAsync, cancellationToken);

        async Task<IReadOnlyList<SqlObjectInfo>> LoadAndStoreAsync()
        {
            var loaded = await LoadAsync(
                NotificationCatalog.LoadingSystemObjects, NotificationOrigin.Typing,
                () => LoadSystemObjects(cancellationToken), subject: "", cancellationToken).ConfigureAwait(false);

            if (loaded is null)
            {
                return Array.Empty<SqlObjectInfo>();
            }

            Volatile.Write(ref _systemObjects, loaded);

            lock (_snapshotLock)
            {
                Volatile.Write(ref _snapshot, CachedSnapshot.WithSystemObjects(loaded));
            }

            return loaded;
        }
    }

    /// <summary>
    /// 依名稱解析物件；限定字是系統結構描述而第一層答不出來時，順便把系統物件載進來。
    /// </summary>
    /// <remarks>
    /// 「這個名稱是哪個物件」只有這一個入口能同時回答使用者物件與系統物件：
    /// 第一層刻意不收 <c>sys</c> 與 <c>INFORMATION_SCHEMA</c>（那一份有一兩千筆），
    /// 而使用者把 <c>sys.triggers</c> 寫進 <c>FROM</c> 就是指名要它。
    /// 少了這一支的症狀是那張表的欄位在每一個位置都列不出來——建議清單、
    /// <c>SELECT *</c> 展開、滑鼠停留與 F12 一起沒有，而畫面上只是「什麼都沒發生」。
    ///
    /// 沒有限定字時一個字都不多查：<c>FROM triggers</c> 在 T-SQL 裡本來就不成立，
    /// 為它載一份一兩千筆的清單只是每一次按鍵多付一輪查詢。
    /// </remarks>
    /// <param name="freshness">
    /// 清單上找不到這個名稱時，「沒有」這個答案能有多舊；剛建好的資料表不在快取的清單裡。
    /// 找得到就直接用：編號換過由 <see cref="GetDetailAsync"/> 處理。
    /// </param>
    public async Task<IReadOnlyList<SqlObjectInfo>> FindObjectsAsync(
        string name,
        string? schemaName,
        SqlMetadataFreshness freshness,
        CancellationToken cancellationToken)
    {
        var snapshot = await GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var matches = snapshot.Find(name, schemaName);

        if (matches.Count > 0)
        {
            return matches;
        }

        if (SqlSystemSchemas.IsSystem(schemaName))
        {
            // 併進快照的是這一支自己，載完之後要讀回最新的那一份。
            await GetSystemObjectsAsync(cancellationToken).ConfigureAwait(false);
            return CachedSnapshot.Find(name, schemaName);
        }

        if (freshness.Accepts(snapshot.LoadedAt))
        {
            return matches;
        }

        snapshot = await LoadSnapshotAsync(
            loaded => freshness.Accepts(loaded.LoadedAt), NotificationOrigin.Typing, cancellationToken).ConfigureAwait(false);
        return snapshot.Find(name, schemaName);
    }

    /// <summary>
    /// 取得一份執行個體名單（定序、語言、時區）與在用的那一個；第一次被問到才查資料庫。
    /// </summary>
    /// <remarks>
    /// 與系統物件同一種處境：一份幾十到幾千筆、只有一個位置用得到、而且不會在一次
    /// 工作階段中途變動的清單，因此同樣只在真的被問到時才載入、不設有效期。
    /// 差別在快取的層級——名單屬於伺服器而不是資料庫，跨目錄共用，
    /// 見 <see cref="SqlServerInstanceListCache"/>；在用的那一個（資料庫的定序、
    /// 登入的語言、伺服器的時區）跟著這份目錄。
    ///
    /// 查不到時回傳 <see cref="SqlInstanceListData.Empty"/> 並且<b>不</b>記進快取，
    /// 與其他層同一條規則。那個位置不會因此空掉：文法上的字與這份指令碼已經寫過的值
    /// 都不必問伺服器，由 Core 那一側補上。
    ///
    /// 連結伺服器的目錄一律回傳空的：名單屬於執行個體，而使用者正在編輯的
    /// 這份指令碼跑在<b>本機</b>那條連線上。把對面那台的名單列出來，
    /// 選中的每一個名稱都可能在這裡不存在，而畫面上看不出差別。
    /// </remarks>
    public async Task<SqlInstanceListData> GetInstanceListAsync(
        SqlInstanceList list,
        CancellationToken cancellationToken)
    {
        if (list is null)
        {
            throw new ArgumentNullException(nameof(list));
        }

        if (_qualifier.IsRemote)
        {
            return SqlInstanceListData.Empty;
        }

        return await GetOrLoadAsync(_instanceListGate, () => FindInstanceList(list), LoadAndStoreAsync, cancellationToken)
            .ConfigureAwait(false);

        async Task<SqlInstanceListData> LoadAndStoreAsync()
        {
            var query = SqlInstanceListQuery.For(list);
            var loaded = await LoadAsync(
                query.EntriesTitle, NotificationOrigin.Typing,
                () => LoadInstanceList(list, query, cancellationToken), subject: "", cancellationToken).ConfigureAwait(false);

            if (loaded is null)
            {
                return SqlInstanceListData.Empty;
            }

            SqlServerInstanceListCache.Set(_connectionSource.ServerCacheKey, list, loaded.Entries);

            lock (_instanceLists)
            {
                _instanceLists[list.Target] = loaded;
            }

            return loaded;
        }
    }

    /// <summary>
    /// 一種目錄物件（登入、使用者、憑證…）的名稱；第一次被問到才查，之後與第一層同一個有效期。
    /// </summary>
    /// <remarks>
    /// 與執行個體名單的差別在會變：<c>CREATE LOGIN</c> 剛執行完，下一句 <c>ALTER LOGIN</c> 就要列得出它，
    /// 所以設有效期、跟著 <see cref="Invalidate"/> 清掉；每份目錄各存一份（使用者與結構描述屬於資料庫）。
    /// 結構描述與資料庫已經在第一層快照裡，不另外查。
    ///
    /// 查不到（權限、這一版沒有那個檢視以外的錯誤、連不上）回空的、不進快取，並在退避期間內不再試，
    /// 與第一層同一條理由：連不上的目標不該讓每一次按鍵都等滿逾時。那一格不會因此空掉，片語的字由 Core 補上。
    /// 連結伺服器的目錄回空的：名稱寫進的是本機這一句。
    /// </remarks>
    public async Task<IReadOnlyList<string>> GetCatalogEntityNamesAsync(
        SqlCatalogEntity entity,
        CancellationToken cancellationToken)
    {
        if (entity is null)
        {
            throw new ArgumentNullException(nameof(entity));
        }

        if (_qualifier.IsRemote)
        {
            return Array.Empty<string>();
        }

        var query = SqlCatalogEntityQuery.For(entity);

        if (query.FromSnapshot is { } select)
        {
            return select(await GetSnapshotAsync(cancellationToken).ConfigureAwait(false));
        }

        return await GetOrLoadAsync(_catalogEntityGate, () => FindCatalogEntity(entity), LoadAndStoreAsync, cancellationToken)
            .ConfigureAwait(false);

        async Task<IReadOnlyList<string>> LoadAndStoreAsync()
        {
            var loaded = await LoadAsync(
                NotificationCatalog.LoadingCatalogEntities, NotificationOrigin.Typing,
                () => LoadCatalogEntity(query.Text!, cancellationToken), entity.KindText, cancellationToken).ConfigureAwait(false);

            lock (_catalogEntities)
            {
                if (loaded is null)
                {
                    _catalogEntityFailures[entity] = DateTimeOffset.UtcNow.UtcTicks;
                    return Array.Empty<string>();
                }

                _catalogEntityFailures.Remove(entity);
                _catalogEntities[entity] = (loaded, DateTimeOffset.UtcNow);
            }

            return loaded;
        }
    }

    /// <summary>快取裡還新鮮的名稱，或退避期間內的空名單；兩者都不必查。都不是時為 null。</summary>
    private IReadOnlyList<string>? FindCatalogEntity(SqlCatalogEntity entity)
    {
        lock (_catalogEntities)
        {
            if (_catalogEntities.TryGetValue(entity, out var hit) && DateTimeOffset.UtcNow - hit.LoadedAt < _lifetime)
            {
                return hit.Names;
            }

            return _catalogEntityFailures.TryGetValue(entity, out var failedAt) &&
                DateTimeOffset.UtcNow.UtcTicks - failedAt < _failureBackoff.Ticks
                    ? Array.Empty<string>()
                    : null;
        }
    }

    private List<string> LoadCatalogEntity(string text, CancellationToken cancellationToken)
    {
        using var connection = _connectionSource.OpenConnection();
        return ReadList(connection, text, record => record.GetString(0), cancellationToken);
    }

    private SqlInstanceListData? FindInstanceList(SqlInstanceList list)
    {
        lock (_instanceLists)
        {
            return _instanceLists.TryGetValue(list.Target, out var data) ? data : null;
        }
    }

    /// <summary>不觸發查詢，只看第二層快取裡有沒有；過期的也算，補新的走 <see cref="WarmDetailAsync"/>。</summary>
    public SqlObjectDetail? FindCachedDetail(int objectId) => _objects.Find(objectId)?.Detail;

    /// <summary>不觸發查詢，只看第四層快取裡有沒有還在有效期內的。</summary>
    /// <remarks>過期的不給：開預覽的人等得起，拿到舊的就不會再問一次。</remarks>
    public SqlObjectStructure? FindCachedStructure(int objectId) =>
        _objects.Find(objectId) is { } entry && _objects.IsFresh(entry) ? entry.Structure : null;

    /// <summary>取得單一物件的欄位、參數與定義；結果會被快取。</summary>
    /// <remarks>
    /// 用快取的那一種過期時<b>先回傳舊的、同時在背景更新</b>，理由與 <see cref="GetSnapshotAsync"/> 相同：
    /// 這一支在按鍵路徑上。
    /// </remarks>
    /// <returns>資料庫取不到時為 <c>null</c>；理由見 <see cref="TryLoad{T}"/>。</returns>
    /// <param name="freshness">能接受多舊的；會寫進編輯器或拿去執行的一律 <see cref="SqlMetadataFreshness.Current"/>。</param>
    /// <param name="origin">
    /// 誰觸發了這一次；同一個查詢在打字路徑與使用者按下去的命令上該有不同的降噪門檻。
    /// </param>
    public async Task<SqlObjectDetail?> GetDetailAsync(
        SqlObjectInfo objectInfo,
        SqlMetadataFreshness freshness,
        CancellationToken cancellationToken,
        NotificationOrigin origin)
    {
        if (objectInfo is null)
        {
            throw new ArgumentNullException(nameof(objectInfo));
        }

        if (_objects.Find(objectInfo.ObjectId) is { } hit && freshness.Accepts(hit.LoadedAt))
        {
            NoteCacheHit(origin, objectInfo.QualifiedName);

            if (!_objects.IsFresh(hit))
            {
                _ = IgnoreFailureAsync(WarmDetailAsync(objectInfo));
            }

            return hit.Detail;
        }

        return await LoadDetailAsync(objectInfo, origin, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>非阻塞地預載單一物件的明細；新鮮、退避或已有預載在途時不另排工作。</summary>
    /// <remarks>回傳本次啟動的工作供平台觀察例外；沒有啟動時是已完成的工作。</remarks>
    public Task WarmDetailAsync(SqlObjectInfo objectInfo)
    {
        if (objectInfo is null)
        {
            throw new ArgumentNullException(nameof(objectInfo));
        }

        return _objects.TryClaim(objectInfo.ObjectId)
            ? LoadDetailAsync(objectInfo, NotificationOrigin.Ambient, CancellationToken.None)
            : Task.CompletedTask;
    }

    /// <summary>向資料庫讀一個物件的明細並記進快取；編號已經換過時改讀現在那一個。</summary>
    /// <returns>讀不到，或資料庫上已經沒有這個物件時為 null；兩者都不得拿快取裡那一份頂替。</returns>
    private async Task<SqlObjectDetail?> LoadDetailAsync(
        SqlObjectInfo objectInfo,
        NotificationOrigin origin,
        CancellationToken cancellationToken)
    {
        // 迴圈而不是一次：手上的清單可能也過期，它指的那一個同樣已經卸除。
        while (true)
        {
            var target = objectInfo;
            var ticket = _objects.Begin();
            var rows = await LoadAsync(
                NotificationCatalog.LoadingColumns, origin,
                () => LoadDetail(target, cancellationToken), target.QualifiedName, cancellationToken).ConfigureAwait(false);

            if (rows is null)
            {
                return null;
            }

            if (rows.Count > 0)
            {
                _objects.Store(rows[0], ticket);
                return rows[0];
            }

            // 舊編號那一筆留著的話，手上還拿著舊物件的呼叫端會一直命中它。
            _objects.Remove(target.ObjectId);

            if (await FindSuccessorAsync(target, origin, cancellationToken).ConfigureAwait(false) is not { } successor)
            {
                return null;
            }

            objectInfo = successor;
        }
    }

    /// <summary>
    /// 這個編號已經查無此物時，同名同種類的物件現在是哪一個；沒有換過時為 null。
    /// </summary>
    /// <remarks>
    /// <c>DROP</c> 之後重新 <c>CREATE</c> 是部署指令碼的常見寫法，名稱沒變而 <c>object_id</c> 換了。
    /// 物件清單還記著舊編號，照著它問只會得到一個沒有內容的物件。清單過期正是它答不出來的原因，
    /// 所以修的是清單本身——每一個讀清單的地方跟著一起對。
    /// </remarks>
    private async Task<SqlObjectInfo?> FindSuccessorAsync(
        SqlObjectInfo objectInfo,
        NotificationOrigin origin,
        CancellationToken cancellationToken)
    {
        // 系統物件不會重建，也不在第一層清單裡。
        if (SqlSystemSchemas.IsSystem(objectInfo.SchemaName))
        {
            return null;
        }

        var current = SqlMetadataFreshness.Current;

        if (Match(CachedSnapshot) is { } known)
        {
            return known;
        }

        return Match(await LoadSnapshotAsync(snapshot => current.Accepts(snapshot.LoadedAt), origin, cancellationToken)
            .ConfigureAwait(false));

        SqlObjectInfo? Match(SqlDatabaseSnapshot snapshot)
        {
            foreach (var candidate in snapshot.Find(objectInfo.Name, objectInfo.SchemaName))
            {
                if (candidate.Kind == objectInfo.Kind)
                {
                    return candidate.ObjectId == objectInfo.ObjectId ? null : candidate;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// 取得單一物件的完整結構：第二層的欄位與參數，加上索引與外來鍵。
    /// </summary>
    /// <remarks>
    /// 只有使用者主動打開結構面板時才會走到這裡，因此可以放心多查兩次；
    /// 按鍵路徑上的 <see cref="GetDetailAsync"/> 不受影響。等得起也就是過期時直接重讀，
    /// 不像那一支先交出舊的。
    /// </remarks>
    /// <returns>
    /// 第二層都取不到時為 <c>null</c>；理由見 <see cref="TryLoad{T}"/>。第二層拿到了
    /// 而第四層失敗時回傳一份標記為不完整的結構，不是 <c>null</c>——說明見下方。
    /// </returns>
    /// <param name="freshness"><inheritdoc cref="GetDetailAsync" path="/param[@name='freshness']"/></param>
    /// <param name="origin"><inheritdoc cref="GetDetailAsync" path="/param[@name='origin']"/></param>
    public async Task<SqlObjectStructure?> GetStructureAsync(
        SqlObjectInfo objectInfo,
        SqlMetadataFreshness freshness,
        CancellationToken cancellationToken,
        NotificationOrigin origin)
    {
        if (objectInfo is null)
        {
            throw new ArgumentNullException(nameof(objectInfo));
        }

        var hit = _objects.Find(objectInfo.ObjectId);

        if (hit is not null && !(_objects.IsFresh(hit) && freshness.Accepts(hit.LoadedAt)))
        {
            hit = null;
        }

        if (hit is not null)
        {
            NoteCacheHit(origin, objectInfo.QualifiedName);
        }

        if (hit?.Structure is { } cached)
        {
            return cached;
        }

        var detail = hit?.Detail ??
            await LoadDetailAsync(objectInfo, origin, cancellationToken).ConfigureAwait(false);

        if (detail is null)
        {
            return null;
        }

        var structure = await BuildStructureAsync(detail, freshness, cancellationToken, origin).ConfigureAwait(false);

        // 第四層失敗不回 null。回 null 的話呼叫端分不出「連不上」與「這一條查詢
        // 壞了」，而結構預覽對 null 只有一句「沒有可用的連線」——第二層明明已經
        // 把欄位畫出來了，那句話會把它整片蓋掉，並且把使用者送去查一個好好的連線。
        // 改成回傳只有第二層、且標記為不完整的結構：給人看的欄位留著，
        // 要拿去執行的指令碼由 CanBuildExecutableScript 擋下並說明原因。
        //
        // 這一份不進快取——失敗不進快取，否則連線恢復之後仍然拿到殘缺的那一份。
        if (structure is null)
        {
            return new SqlObjectStructure(detail, structureUnavailable: true);
        }

        _objects.Attach(structure);
        return structure;
    }

    /// <summary>在一份明細上補齊第四層；問不到時為 null。</summary>
    private async Task<SqlObjectStructure?> BuildStructureAsync(
        SqlObjectDetail detail,
        SqlMetadataFreshness freshness,
        CancellationToken cancellationToken,
        NotificationOrigin origin)
    {
        // 條件約束身上沒有自己的定義，它要的是父物件那一份結構；接上去之後
        // 指令碼與預覽都走既有的那條路，這一層不另組任何一段 T-SQL。
        if (detail.Object.Kind == SqlObjectKind.Constraint)
        {
            var parent = await LoadConstraintParentAsync(detail.Object, freshness, cancellationToken, origin)
                .ConfigureAwait(false);
            return new SqlObjectStructure(detail, parent: parent);
        }

        // 索引與外來鍵只有本身就是一張資料表的那幾類查得出東西。資料表值函式
        // 這一輪也有資料行了，但它的指令碼來自定義本文，索引寫不進
        // CREATE FUNCTION——為它多跑一次第四層查詢，換不到任何顯示得出來的分頁。
        return detail.Object.Kind.IsTableShaped()
            ? await LoadAsync(
                NotificationCatalog.LoadingIndexes, origin,
                () => LoadStructure(detail, cancellationToken), detail.Object.QualifiedName, cancellationToken).ConfigureAwait(false)
            : new SqlObjectStructure(detail);
    }

    /// <summary>
    /// 條件約束所屬的那張資料表的結構；問不到時為 null。
    /// </summary>
    /// <remarks>
    /// 兩步：一條只取識別欄位的查詢問出父物件是誰，然後走<b>同一個</b>
    /// <see cref="GetStructureAsync"/> 把它的第四層載回來。自己再寫一組
    /// 「條件約束專用」的目錄查詢就是第二份索引、外來鍵與 CHECK 的讀法，
    /// 而兩份遲早會在其中一邊改了之後給出不同的答案。
    ///
    /// 父物件的結構本身有快取，所以同一張表上的第二個條件約束不再問伺服器；
    /// 反過來，使用者接著打開那張表時也直接命中這一次載入的結果。
    ///
    /// 失敗一律降級成 null：呼叫端拿到的是一份沒有父物件的結構，而它會被
    /// <see cref="SqlObjectStructure.CanBuildExecutableScript"/> 擋下並說明原因。
    /// </remarks>
    private async Task<SqlObjectStructure?> LoadConstraintParentAsync(
        SqlObjectInfo constraint,
        SqlMetadataFreshness freshness,
        CancellationToken cancellationToken,
        NotificationOrigin origin)
    {
        var parent = await GetParentAsync(constraint, cancellationToken, origin).ConfigureAwait(false);

        return parent is null
            ? null
            : await GetStructureAsync(parent.Object, freshness, cancellationToken, origin).ConfigureAwait(false);
    }

    /// <summary>
    /// 這個物件掛在誰身上，以及它自己是哪一種；問不到時為 null。
    /// </summary>
    /// <remarks>
    /// 只有條件約束與觸發程序答得出東西，其餘種類在 <c>sys.objects</c> 上沒有
    /// <c>parent_object_id</c>，這一趟回空。
    ///
    /// <b>一條查詢，不載入第四層</b>：問「它掛在哪一張表上」與問「那張表長什麼樣子」
    /// 是兩件事，而物件總管的導航只要前者。走結構那條路的話，跳到一個條件約束要先把
    /// 整張表的索引、外來鍵與擴充屬性都載回來，而那一份一個欄位都用不到。
    ///
    /// 不進快取：使用者一次只會按一次導航，而快取一份會讓改過名的節點指到舊名稱。
    /// 失敗一律降級成 null，呼叫端自己說那一句。
    /// </remarks>
    public async Task<SqlObjectParent?> GetParentAsync(
        SqlObjectInfo child,
        CancellationToken cancellationToken,
        NotificationOrigin origin = NotificationOrigin.Ambient)
    {
        if (child is null) throw new ArgumentNullException(nameof(child));

        var rows = await LoadAsync(
            NotificationCatalog.LoadingObjects, origin,
            () => LoadParent(child, cancellationToken), child.QualifiedName, cancellationToken).ConfigureAwait(false);

        return rows is { Count: > 0 } ? rows[0] : null;
    }

    private List<SqlObjectParent> LoadParent(SqlObjectInfo child, CancellationToken cancellationToken)
    {
        using var connection = _connectionSource.OpenConnection();

        // 父物件與子物件一定在同一個資料庫、同一台伺服器上；帶著同一組座標，
        // 下游才換得到正確的那一份目錄（object_id 只在它自己那個資料庫裡唯一）。
        return ReadList(
            connection,
            SqlMetadataQueries.ObjectParent,
            record => SqlMetadataReader.ReadObjectParent(record, child.DatabaseName, child.ServerName),
            cancellationToken,
            child.ObjectId);
    }

    private SqlObjectStructure LoadStructure(SqlObjectDetail detail, CancellationToken cancellationToken)
    {
        // 擴充屬性與索引、外來鍵同一層：那幾份資料一定是一起要的，所以同一趟問完。
        var batch = new SqlMetadataBatch();
        var indexRows = batch.Add(SqlMetadataQueries.Indexes, SqlMetadataReader.ReadIndexRow);
        var extendedProperties = batch.Add(SqlMetadataQueries.ExtendedProperties, SqlMetadataReader.ReadExtendedProperty);
        var foreignKeyRows = new List<SqlForeignKeyRow>();
        var checkConstraints = new List<SqlCheckConstraint>();
        var storage = new List<SqlTableStorage>();
        var protections = new List<SqlColumnProtection>();
        var triggers = new List<SqlTriggerInfo>();

        if (detail.Object.Kind is SqlObjectKind.Table or SqlObjectKind.TableType)
        {
            checkConstraints = batch.Add(SqlMetadataQueries.CheckConstraints, SqlMetadataReader.ReadCheckConstraint);
        }

        if (detail.Object.Kind == SqlObjectKind.TableType)
        {
            storage = batch.Add(SqlMetadataQueries.TableTypeForm, SqlMetadataReader.ReadTableTypeForm);
        }

        // 只有資料表有外來鍵、檔案群組與觸發程序；別的種類問了只會拿到空的。
        // 觸發程序只有指令碼要它，結構面板不列。
        if (detail.Object.Kind == SqlObjectKind.Table)
        {
            foreignKeyRows = batch.Add(SqlMetadataQueries.ForeignKeys, SqlMetadataReader.ReadForeignKeyRow);
            storage = batch.Add(SqlMetadataQueries.TableStorage, SqlMetadataReader.ReadTableStorage);
            triggers = batch.Add(SqlMetadataQueries.Triggers, SqlMetadataReader.ReadTrigger);

            if (!_qualifier.IsRemote)
            {
                protections = batch.Add(SqlMetadataQueries.ColumnProtections, SqlMetadataReader.ReadColumnProtection);
            }
        }

        using (var connection = _connectionSource.OpenConnection())
        {
            Run(connection, batch, cancellationToken, detail.Object.ObjectId);
        }

        return new SqlObjectStructure(
            detail,
            SqlIndexInfo.FromRows(indexRows),
            SqlForeignKeyInfo.FromRows(foreignKeyRows),
            extendedProperties,
            checkConstraints,
            storage.Count > 0 ? storage[0] : SqlTableStorage.None,
            triggers)
        {
            ColumnProtections = protections
        };
    }

    private bool IsFresh(SqlDatabaseSnapshot snapshot)
    {
        return !snapshot.IsEmpty && DateTimeOffset.UtcNow - snapshot.LoadedAt < _lifetime;
    }

    private SqlDatabaseSnapshot LoadSnapshot(CancellationToken cancellationToken)
    {
        // 取的是出發的時刻：等待期間才建好的物件不在這一份裡。
        var loadedAt = DateTimeOffset.UtcNow;
        using var connection = _connectionSource.OpenConnection();

        // 連結伺服器本身那一格（LibMirror.）要的只有資料庫清單。物件與結構描述
        // 要再往右一格才問得到，在這裡先撈一份等於對那台伺服器多送兩輪
        // 誰也不會看的查詢——而那兩輪的延遲由對方決定。
        if (_qualifier.IsServerRoot)
        {
            return new SqlDatabaseSnapshot(
                string.Empty,
                Array.Empty<SqlObjectInfo>(),
                Array.Empty<string>(),
                ReadDatabases(connection, cancellationToken),
                loadedAt);
        }

        // 每一筆都記下自己是從哪台伺服器的哪個資料庫來的。object_id 只在單一
        // 資料庫裡唯一，而下游（滑鼠停留、結構預覽、F12、提交後展開）拿著這個物件
        // 回頭要第二、三、四層時，必須換到同一份目錄才問得到對的東西。
        var databaseName = _qualifier.DatabaseName ?? _connectionSource.DatabaseName;

        var objects = ReadList(
                connection,
                SqlMetadataQueries.Objects,
                record => SqlMetadataReader.ReadObject(record, databaseName, _qualifier.ServerName),
                cancellationToken)
            .FindAll(info => info.Kind != SqlObjectKind.Unknown);

        var schemas = ReadList(
            connection,
            SqlMetadataQueries.Schemas,
            record => record.GetString(0),
            cancellationToken);

        // 連結伺服器上再掛的連結伺服器沒有用：T-SQL 沒有五段式名稱。
        return new SqlDatabaseSnapshot(
            databaseName,
            objects,
            schemas,
            ReadDatabases(connection, cancellationToken),
            loadedAt,
            _qualifier.IsRemote ? null : ReadLinkedServers(connection, cancellationToken));
    }

    /// <remarks>
    /// 資料庫清單查不到不該讓整份快照失敗：權限不足時 sys.databases 仍會回傳
    /// 至少一列，但自訂的伺服器角色設定確實有可能整個擋掉。少了 USE 的建議
    /// 遠比整個物件清單都拿不到輕微。
    /// </remarks>
    private List<string> ReadDatabases(IDbConnection connection, CancellationToken cancellationToken)
    {
        return TryLoad(NotificationCatalog.LoadingDatabases, NotificationOrigin.Typing, () => ReadList(
            connection,
            SqlMetadataQueries.Databases,
            record => record.GetString(0),
            cancellationToken)) ?? new List<string>();
    }

    /// <remarks>
    /// 與資料庫清單同理，查不到就當成一台都沒掛。這條查的是<b>本機</b>的
    /// <c>sys.servers</c>，不對任何一台連結伺服器送出查詢——真正要跨過去的
    /// 是使用者打出那個名字之後的事。
    /// </remarks>
    private List<string> ReadLinkedServers(IDbConnection connection, CancellationToken cancellationToken)
    {
        return TryLoad(NotificationCatalog.LoadingLinkedServers, NotificationOrigin.Typing, () => ReadList(
            connection,
            SqlMetadataQueries.LinkedServers,
            record => record.GetString(0),
            cancellationToken)) ?? new List<string>();
    }

    private SqlInstanceListData LoadInstanceList(
        SqlInstanceList list,
        SqlInstanceListQuery query,
        CancellationToken cancellationToken)
    {
        using var connection = _connectionSource.OpenConnection();

        // 同一台伺服器已經問過就不再問第二次；那一份與連到哪個資料庫無關。
        var entries = SqlServerInstanceListCache.TryGet(_connectionSource.ServerCacheKey, list, out var shared)
            ? shared
            : ReadList(
                connection,
                query.Entries,
                record => new SqlInstanceListEntry(
                    record.GetString(0),
                    record.FieldCount > 1 && !record.IsDBNull(1) ? record.GetString(1) : null),
                cancellationToken);

        return new SqlInstanceListData(entries, ReadInUse(connection, query, cancellationToken));
    }

    /// <remarks>
    /// 與資料庫清單同理：這一個查不到不該讓整份名單跟著沒有。少了它只是
    /// 「排在最前面的那一個不見了」，而整份名單沒有的話那個位置只剩文法上的字。
    /// </remarks>
    private string? ReadInUse(IDbConnection connection, SqlInstanceListQuery query, CancellationToken cancellationToken)
    {
        var rows = TryLoad(query.InUseTitle, NotificationOrigin.Typing, () => ReadList(
            connection,
            query.InUse,
            record => record.IsDBNull(0) ? null : record.GetString(0),
            cancellationToken));

        return rows is { Count: > 0 } ? rows[0] : null;
    }

    private List<SqlObjectInfo> LoadSystemObjects(CancellationToken cancellationToken)
    {
        using var connection = _connectionSource.OpenConnection();

        return ReadList(
                connection,
                SqlMetadataQueries.SystemObjects,
                record => SqlMetadataReader.ReadObject(record, _connectionSource.DatabaseName),
                cancellationToken)
            .FindAll(info => info.Kind != SqlObjectKind.Unknown);
    }

    /// <summary>讀一個物件的明細；資料庫上沒有這個編號時是空的。</summary>
    private List<SqlObjectDetail> LoadDetail(SqlObjectInfo objectInfo, CancellationToken cancellationToken)
    {
        var batch = new SqlMetadataBatch();

        // sys.columns 只收使用者物件：sys.triggers、INFORMATION_SCHEMA.TABLES 這些
        // 系統檢視的資料行一列都不在上面，拿它去問的結果是「查詢成功，但沒有欄位」，
        // 而那與權限不足看起來一模一樣。參數與定義同理，下面各走自己那條 *For。
        var columns = objectInfo.Kind.HasCatalogColumns()
            ? batch.Add(SqlMetadataQueries.ColumnsFor(objectInfo.SchemaName), SqlMetadataReader.ReadColumn)
            : new List<SqlColumnInfo>();

        // 說明與資料行同一層：滑鼠停留提示只讀快取、不等查詢，併進第四層的話
        // 提示上只有「剛好開過結構」的物件才有說明，而畫面上看不出那個差別。
        // 一列都沒有就是這個編號查無此物；資料行的說明跟著 sys.columns 的 LEFT JOIN 一起回來。
        var description = batch.Add(SqlMetadataQueries.ObjectDescription, ReadFirstText);

        var parameters = new List<SqlParameterInfo>();
        var definition = AddDefinition(batch, objectInfo);

        if (objectInfo.Kind.IsModule())
        {
            parameters = batch.Add(SqlMetadataQueries.ParametersFor(objectInfo.SchemaName), SqlMetadataReader.ReadParameter);
        }

        using (var connection = _connectionSource.OpenConnection())
        {
            Run(connection, batch, cancellationToken, objectInfo.ObjectId);
        }

        if (description.Count == 0)
        {
            return new List<SqlObjectDetail>();
        }

        var (implementation, text) = definition();

        return new List<SqlObjectDetail>
        {
            new(objectInfo, columns, parameters, text, description[0], implementation)
        };
    }

    /// <summary>把「這一種物件的定義從哪裡來」加進這一批；讀完之後再取結果。</summary>
    /// <remarks>
    /// 同義字與序列的定義是目錄檢視上的那幾個欄位組成的 <c>CREATE</c>，與模組的定義放進同一個欄位
    /// （<see cref="SqlObjectDetail.Definition"/>）：對所有下游而言它們就是同一件事，一段照著執行就會
    /// 得到這個物件的 T-SQL。分成兩個欄位的話，滑鼠停留提示、預覽的指令碼分頁與 F12 每一條都要多問一次
    /// 「這一種要看哪一個欄位」，而漏掉的那一條會安靜地退回「沒有定義」。
    /// </remarks>
    private static Func<(SqlObjectImplementation Implementation, string? Text)> AddDefinition(
        SqlMetadataBatch batch,
        SqlObjectInfo objectInfo)
    {
        if (objectInfo.Kind.IsModule())
        {
            var module = batch.Add(SqlMetadataQueries.DefinitionFor(objectInfo.SchemaName), SqlMetadataReader.ReadModuleDefinition);

            return () =>
            {
                // 一列都沒有（物件已卸除或這個登入完全看不到它）時照 T-SQL 模組解釋，
                // 與查到那一列而本文是 NULL 的說法相同。
                var (implementation, text) = module.Count > 0 ? module[0] : default;
                return (implementation, string.IsNullOrWhiteSpace(text) ? null : text);
            };
        }

        switch (objectInfo.Kind)
        {
            case SqlObjectKind.Synonym:
                var target = batch.Add(SqlMetadataQueries.SynonymBase, ReadFirstText);
                return () => (default, SqlCatalogScript.ForSynonym(objectInfo, target.Count == 0 ? null : target[0]));

            case SqlObjectKind.Sequence:
                var sequence = batch.Add(SqlMetadataQueries.Sequence, SqlMetadataReader.ReadSequence);
                return () => (default, SqlCatalogScript.ForSequence(objectInfo, sequence.Count == 0 ? null : sequence[0]));

            default:
                return () => (default, null);
        }
    }

    private static string? ReadFirstText(IDataRecord record) => record.IsDBNull(0) ? null : record.GetString(0);

    /// <summary>
    /// 跑一次查詢，把每一列讀成 <typeparamref name="T"/>。
    /// </summary>
    private List<T> ReadList<T>(
        IDbConnection connection,
        string commandText,
        Func<IDataRecord, T> read,
        CancellationToken cancellationToken,
        int? objectId = null)
    {
        var batch = new SqlMetadataBatch();
        var rows = batch.Add(commandText, read);
        Run(connection, batch, cancellationToken, objectId);
        return rows;
    }

    /// <summary>送出一批查詢並讀完；這個目錄的每一條查詢都從這裡出去。</summary>
    /// <remarks>
    /// 每個查詢各自寫一次 command、parameter、reader 迴圈與取消檢查，漏掉哪一項
    /// 都不會編譯失敗：漏 timeout 是連線掛住、漏取消檢查是使用者換了資料庫
    /// 還在讀舊的、漏 dispose 是連線池被吃光。
    ///
    /// 限定字與參數的決定也在這裡：跨伺服器時 <c>@objectId</c> 必須內嵌成常值
    /// （<c>OPENQUERY</c> 的內層是字串常值，參數傳不進去），漏掉的那一條查詢
    /// 會變成執行期的「必須宣告純量變數」，而 <c>TryLoad</c> 會把它降級成
    /// 「這一輪沒有資料」——症狀是那一層安靜地空掉。
    /// </remarks>
    /// <param name="objectId">要帶 @objectId 參數時的物件識別碼；查詢不吃參數時為 null。</param>
    private void Run(
        IDbConnection connection,
        SqlMetadataBatch batch,
        CancellationToken cancellationToken,
        int? objectId = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = batch.Compose(text => _qualifier.Compose(text, objectId));

        // 逾時是每一條查詢的額度；整批只給一條的份，慢的連結伺服器上原本問得完的就變成逾時。
        command.CommandTimeout = batch.Count * (_qualifier.IsRemote ? RemoteCommandTimeoutSeconds : _commandTimeoutSeconds);

        if (objectId is { } id && !_qualifier.IsRemote)
        {
            SqlQuerySession.AddParameter(
                command, new SqlQueryParameter(SqlMetadataQueries.ObjectIdParameterName, DbType.Int32, id));
        }

        using var reader = command.ExecuteReader();
        batch.Read(reader, cancellationToken);
    }
}
