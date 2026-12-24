using SqlAssist.Core.Keywords;

namespace SqlAssist.Metadata.Querying;

/// <summary>
/// 中繼資料查詢。刻意分層，讓第一次按鍵只付出最小代價：
/// 第一層只取物件名稱，第二、三層等到使用者真的選取或停留在某個物件才查，
/// 第四層的索引與外來鍵只有打開結構面板時才查。
/// </summary>
public static class SqlMetadataQueries
{
    /// <summary>參數名稱：目標物件的 object_id。</summary>
    public const string ObjectIdParameterName = "@objectId";

    /// <summary>
    /// <c>sys.objects.type</c> 裡使用者認得的那幾種；第一層與搜尋索引共用。種類由讀取端的 <see cref="Model.SqlObjectKind"/> 對應決定。
    /// </summary>
    /// <remarks>兩邊各寫一份的症狀是新增一種之後只有建議清單列得出來、SQL Search 搜不到，或反過來。</remarks>
    internal const string UserObjectTypes = "('U', 'V', 'P', 'PC', 'FN', 'IF', 'TF', 'FS', 'FT', 'TR', 'TA', 'SO')";

    /// <summary>
    /// 第一層：物件清單。只取識別欄位，不含定義本文——真實資料庫裡
    /// sys.sql_modules.definition 動輒數 MB，不能在每次開啟編輯器時全部拉回來。
    /// </summary>
    /// <remarks>
    /// 同義字與資料表型別不在 <c>sys.objects</c> 裡，各自 UNION 進來並貼上
    /// <c>SN</c>、<c>TT</c> 這兩個自訂標籤——那不是 <c>sys.objects.type</c> 的代碼，
    /// 而是為了讓三份結果共用同一個對應表。
    ///
    /// 資料表型別取的是 <c>type_table_object_id</c> 而不是 <c>user_type_id</c>：
    /// 快取以 object_id 為鍵，用型別自己的識別碼會與真的物件撞在一起；
    /// 而那個 object_id 同時正好是它的欄位在 <c>sys.columns</c> 裡的鍵。
    /// </remarks>
    public const string Objects = @"
SELECT
    o.object_id,
    s.name AS schema_name,
    o.name AS object_name,
    o.type
FROM sys.objects AS o
INNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id
WHERE o.is_ms_shipped = 0
  AND o.type IN " + UserObjectTypes + @"
UNION ALL
SELECT
    sn.object_id,
    s.name AS schema_name,
    sn.name AS object_name,
    'SN' AS type
FROM sys.synonyms AS sn
INNER JOIN sys.schemas AS s ON s.schema_id = sn.schema_id
WHERE sn.is_ms_shipped = 0
UNION ALL
SELECT
    tt.type_table_object_id AS object_id,
    s.name AS schema_name,
    tt.name AS object_name,
    'TT' AS type
FROM sys.table_types AS tt
INNER JOIN sys.schemas AS s ON s.schema_id = tt.schema_id
WHERE tt.is_user_defined = 1;";

    /// <summary>
    /// 系統物件：<c>sys</c> 與 <c>INFORMATION_SCHEMA</c> 底下的目錄檢視、動態管理檢視
    /// 與系統預存程序。
    /// </summary>
    /// <remarks>
    /// <b>與第一層分開，而且只在使用者真的打出 <c>sys.</c> 或落在 <c>EXEC </c> 之後
    /// 才查。</b>光是一個使用者資料庫底下，這一份就有一兩千列——併進第一層等於讓每一次
    /// 開啟查詢視窗都多付兩倍的代價，換來的東西九成的時間沒有人要。
    ///
    /// 只收這兩個結構描述：<c>sys.all_objects</c> 裡 <c>is_ms_shipped = 1</c> 的東西
    /// 還包含一堆內部物件，而使用者打得出來的就是這兩個名字。
    ///
    /// <c>X</c> 是擴充預存程序，<c>sp_executesql</c> 就在那一類；型別代碼原樣交出，
    /// 種類與實作方式都由讀取端的同一份對應決定。
    /// </remarks>
    public const string SystemObjects = @"
SELECT
    o.object_id,
    s.name AS schema_name,
    o.name AS object_name,
    o.type
FROM sys.all_objects AS o
INNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id
WHERE o.is_ms_shipped = 1
  AND s.name IN ('sys', 'INFORMATION_SCHEMA')
  AND o.type IN ('U', 'V', 'P', 'PC', 'X', 'FN', 'IF', 'TF', 'FS', 'FT');";

    /// <summary>第一層：結構描述清單。</summary>
    public const string Schemas = @"
SELECT s.name
FROM sys.schemas AS s
WHERE s.name NOT IN ('sys', 'INFORMATION_SCHEMA')
  AND s.principal_id <> 4
ORDER BY s.name;";

    /// <summary>
    /// 第一層：資料庫清單，供 <c>USE</c> 之後的建議使用。
    /// </summary>
    /// <remarks>
    /// 只列線上（state = 0）的資料庫：離線或還原中的資料庫 <c>USE</c> 不進去，
    /// 列出來只會讓使用者選到一個必定失敗的名稱。
    ///
    /// <c>HAS_DBACCESS</c> 把沒有權限的資料庫濾掉——在共用主機上
    /// <c>sys.databases</c> 看得到的名稱遠多於使用者進得去的。
    /// 它對離線資料庫回傳 NULL，因此比較寫成 = 1 而不是 &lt;&gt; 0。
    /// </remarks>
    public const string Databases = @"
SELECT d.name
FROM sys.databases AS d
WHERE d.state = 0
  AND HAS_DBACCESS(d.name) = 1
ORDER BY d.name;";

    /// <summary>
    /// 第一層：這台伺服器掛的連結伺服器，四段式名稱的第一段。
    /// </summary>
    /// <remarks>
    /// <c>is_linked = 1</c> 把自己這一列（<c>server_id = 0</c>）排除掉：本機伺服器
    /// 的名字寫在四段式名稱裡雖然合法，走的卻不是連結伺服器那條路，
    /// 列進來會讓使用者選到一條繞遠路的寫法。
    ///
    /// <c>sys.servers</c> 依權限過濾列，沒有權限的登入看到的是空的而不是錯誤，
    /// 所以這條查詢不需要另外的降級。
    /// </remarks>
    public const string LinkedServers = @"
SELECT s.name
FROM sys.servers AS s
WHERE s.is_linked = 1
ORDER BY s.name;";

    /// <summary>
    /// 這台伺服器支援的定序名稱。
    /// </summary>
    /// <remarks>
    /// <c>sys.fn_helpcollations()</c> 從 SQL Server 2000 就有，而且不看權限——
    /// 這是一份與資料無關的常數表。與物件清單分開快取，見 <c>SqlServerInstanceListCache</c>。
    ///
    /// 不做成寫死的內建目錄：SQL Server 2019 之後有五千五百筆以上，
    /// 而每一版都在增加——寫死的那一份會在下一版開始漏掉名稱，
    /// 而漏掉哪一個使用者完全看不出來。
    /// </remarks>
    public const string Collations = @"
SELECT c.name
FROM sys.fn_helpcollations() AS c
ORDER BY c.name;";

    /// <summary>
    /// 目前這個資料庫的定序。
    /// </summary>
    /// <remarks>
    /// 與定序名單分開查：這一個屬於資料庫，名單屬於伺服器，兩者的快取層級不同。
    ///
    /// 走 <c>DATABASEPROPERTYEX</c> 而不是 <c>sys.databases.collation_name</c>：
    /// 後者在共用主機上讀得到的列只有自己進得去的那幾個，而這條查的正是
    /// 目前連線的那一個——問自己一定答得出來。查不到時是 NULL，
    /// 呼叫端當成「這一輪沒有」，不是錯誤。
    /// </remarks>
    public const string DatabaseCollation = @"
SELECT CONVERT(nvarchar(128), DATABASEPROPERTYEX(DB_NAME(), 'Collation'));";

    /// <summary>
    /// 這台伺服器支援的語言名稱與英文別名。
    /// </summary>
    /// <remarks>
    /// <c>sys.syslanguages</c> 是相容性檢視，但從 SQL Server 2000 起每一版都有，而且沒有
    /// 對應的新目錄檢視。別名一起讀：名稱是當地寫法（<c>Deutsch</c>），使用者記得的常是
    /// 別名（<c>German</c>）。
    /// </remarks>
    public const string Languages = @"
SELECT l.name, l.alias
FROM sys.syslanguages AS l
ORDER BY l.name;";

    /// <summary>
    /// 這條連線的語言，也就是登入的預設語言。
    /// </summary>
    /// <remarks>
    /// 中繼資料用的是自己開的連線，問得到的是登入的預設語言，不是查詢視窗裡
    /// <c>SET LANGUAGE</c> 之後的那一個；後者寫在指令碼裡，由指令碼已用值那一份補上。
    /// </remarks>
    public const string LoginLanguage = @"
SELECT CONVERT(nvarchar(128), @@LANGUAGE);";

    /// <summary>
    /// 這台伺服器支援的時區名稱與目前的 UTC 位移。
    /// </summary>
    /// <remarks>
    /// <c>sys.time_zone_info</c> 從 SQL Server 2016 起才有。直接 SELECT 的話整句在舊版上是
    /// 「無效的物件名稱」，降級會把它變成「這一輪沒有資料」，而失敗不進快取，每一次都再撞一次。
    /// 所以先問它在不在，在才用動態 SQL 讀：舊版得到一份成功的空名單，那一版本來就沒有
    /// <c>AT TIME ZONE</c>。
    /// </remarks>
    public const string TimeZones = @"
IF EXISTS (SELECT 1 FROM sys.all_views AS v WHERE v.name = N'time_zone_info' AND v.schema_id = 4)
    EXEC (N'SELECT z.name, z.current_utc_offset FROM sys.time_zone_info AS z ORDER BY z.name;');";

    /// <summary>
    /// 伺服器的時區。
    /// </summary>
    /// <remarks>
    /// <c>CURRENT_TIMEZONE_ID()</c> 要 SQL Server 2022（與 Azure SQL）才有，而版本號分不出
    /// Azure（永遠回 12）。所以直接試：包在動態 SQL 裡，認不得這個函式時是下一層的編譯錯誤，
    /// 接得住，回一列 NULL——這一版問不到不是失敗，不該進「詳細記錄」。
    /// </remarks>
    public const string ServerTimeZone = @"
BEGIN TRY
    EXEC (N'SELECT CONVERT(nvarchar(128), CURRENT_TIMEZONE_ID());');
END TRY
BEGIN CATCH
    SELECT CONVERT(nvarchar(128), NULL);
END CATCH;";

    /// <summary>
    /// 第二層：單一物件的欄位。主索引鍵資訊由 sys.indexes／sys.index_columns 帶出，
    /// 讓滑鼠停留提示能直接標示 PK。
    /// </summary>
    /// <remarks>
    /// 後來的版本才有的欄位（<c>GENERATED ALWAYS</c>、稀疏、遮罩、加密、<c>vector</c>）
    /// 全部從 <see cref="NoNewerColumn"/> 那條退路讀，查詢裡沒有第二種寫法。
    ///
    /// 識別值的種子與遞增量在伺服器端就 <c>CONVERT</c> 成字串：那兩欄是
    /// <c>sql_variant</c>，用 <c>GetValue</c> 收到的是裝箱的原生型別，
    /// 一個 <c>decimal(38,0)</c> 的識別資料行會讓任何一種整數轉型當場溢位。
    ///
    /// 資料行的說明（<c>MS_Description</c>）掛在這一條上而不是另開一次查詢：
    /// <c>sys.extended_properties</c> 的鍵是 class＋major_id＋minor_id＋name，
    /// 四個都給定就最多接得到一列，多的只有一欄，不是多一輪來回。
    /// 值同樣在伺服器端 <c>CONVERT</c>——它也是 <c>sql_variant</c>。
    ///
    /// <c>type_schema_name</c> 只有使用者定義的型別才有值：內建型別不帶結構描述，
    /// 別名型別少了它，在預設結構描述不同的登入底下就是「找不到資料類型」。
    /// </remarks>
    public const string Columns = ColumnsHead + "sys.columns" + ColumnsMiddle + "sys.columns" + ColumnsTail;

    /// <summary>
    /// 第二層：系統物件的欄位。
    /// </summary>
    /// <remarks>
    /// 與 <see cref="Columns"/> 是同一份本體，只換掉資料行的目錄檢視：
    /// <c>sys.columns</c> 只收使用者物件，<c>sys.triggers</c>、
    /// <c>INFORMATION_SCHEMA.TABLES</c> 這一類系統檢視的資料行全都只在
    /// <c>sys.all_columns</c> 上。抄成第二份完整查詢的症狀是改了一邊另一邊沒改，
    /// 而少掉的那幾欄在畫面上看不出來。
    ///
    /// 反過來讓所有物件都走 <c>sys.all_columns</c> 也不行：那是一個聯集檢視，
    /// 而這一條在「使用者選了一張表」的路徑上，多付的是每一張使用者資料表。
    /// </remarks>
    public const string SystemColumns =
        ColumnsHead + "sys.all_columns" + ColumnsMiddle + "sys.all_columns" + ColumnsTail;

    /// <summary>
    /// 某個結構描述底下的物件該問哪一條欄位查詢。
    /// </summary>
    /// <remarks>
    /// 判斷放在查詢這一邊而不是載入那一邊：那裡拿得到的只有「這個物件是誰」，
    /// 而「這個名稱要問哪一個目錄檢視」是查詢自己的事，也只有在這裡測得到。
    /// </remarks>
    public static string ColumnsFor(string? schemaName)
    {
        return SqlSystemSchemas.IsSystem(schemaName) ? SystemColumns : Columns;
    }

    /// <summary>欄位查詢的前半段，到資料行的目錄檢視名稱為止。</summary>
    private const string ColumnsHead = @"
SELECT
    c.column_id,
    c.name AS column_name,
    t.name AS type_name,
    c.max_length,
    c.precision,
    c.scale,
    c.is_nullable,
    c.is_identity,
    c.is_computed,
    CONVERT(bit, CASE WHEN pkc.column_id IS NULL THEN 0 ELSE 1 END) AS is_primary_key,
    dc.definition AS default_definition,
    cc.definition AS computed_definition,
    CONVERT(bit, CASE WHEN newer.generated_always_type > 0 THEN 1 ELSE 0 END) AS is_generated_always,
    c.collation_name,
    CONVERT(nvarchar(64), ic.seed_value) AS identity_seed,
    CONVERT(nvarchar(64), ic.increment_value) AS identity_increment,
    dc.name AS default_constraint_name,
    dc.is_system_named AS default_is_system_named,
    cc.is_persisted,
    newer.is_sparse,
    c.is_rowguidcol,
    CONVERT(nvarchar(max), ep.value) AS column_description,
    newer.vector_dimensions,
    newer.vector_base_type_desc,
    newer.generated_always_type,
    newer.is_hidden,
    newer.is_column_set,
    ic.is_not_for_replication,
    CASE WHEN t.is_user_defined = 1 THEN ts.name END AS type_schema_name,
    xs.name AS xml_collection_schema_name,
    xc.name AS xml_collection_name,
    c.is_xml_document,
    CONVERT(bit, CASE
        WHEN newer.is_masked = 1 OR newer.encryption_type IS NOT NULL THEN 1
        ELSE 0
    END) AS is_protected
FROM ";

    /// <summary>
    /// <c>vector</c> 維度與基底型別的退路：SQL Server 2025 之前那兩欄讀成 NULL。
    /// </summary>
    /// <remarks>
    /// <c>sys.columns.vector_dimensions</c> 與 <c>vector_base_type_desc</c> 要 SQL Server 2025 才有，
    /// 直接 SELECT 會讓整份欄位查詢在舊版上變成語法錯誤；<c>COLUMNPROPERTY</c> 沒有對應的屬性，
    /// 依版本組字串則要先知道版本，而連結伺服器上那台的版本不是這條連線的版本。
    ///
    /// 所以靠子查詢的名稱解析：<c>OUTER APPLY</c> 裡不加限定字的欄位先在內層的目錄檢視找，
    /// 找不到才往外層綁，而外層只有這張一列的衍生資料表有同名欄位。新版綁到目錄檢視、
    /// 舊版綁到這裡的 NULL，同一個字串在兩邊都編譯得過。內層一加限定字（<c>v.vector_dimensions</c>）
    /// 這條退路就斷了。基底型別讀 <c>_desc</c>：它的值就是 T-SQL 的寫法（<c>float16</c>），
    /// 不必在這裡維護一份代碼對照。
    /// </remarks>
    internal const string NoVector = @"(
    SELECT
        CONVERT(int, NULL) AS vector_dimensions,
        CONVERT(nvarchar(10), NULL) AS vector_base_type_desc
) AS no_vector";

    /// <summary>
    /// 後來的版本才有的資料行欄位；較舊的執行個體上讀成 NULL。
    /// </summary>
    /// <remarks>
    /// 與 <see cref="NoVector"/> 同一條退路。不走 <c>COLUMNPROPERTY</c>：它認不得的屬性名稱
    /// 雖然也回 NULL，但加不了限定字，連結伺服器上會在對方登入的預設資料庫裡找這個
    /// object_id，於是稀疏與 <c>GENERATED ALWAYS</c> 在那一頭一律問不到。
    /// </remarks>
    private const string NoNewerColumn = @"(
    SELECT
        CONVERT(int, NULL) AS vector_dimensions,
        CONVERT(nvarchar(10), NULL) AS vector_base_type_desc,
        CONVERT(tinyint, NULL) AS generated_always_type,
        CONVERT(bit, NULL) AS is_hidden,
        CONVERT(bit, NULL) AS is_sparse,
        CONVERT(bit, NULL) AS is_column_set,
        CONVERT(bit, NULL) AS is_masked,
        CONVERT(int, NULL) AS encryption_type
) AS no_newer_column";

    /// <summary>欄位查詢的中段，兩個目錄檢視名稱之間；內層的名稱解析見 <see cref="NoVector"/>。</summary>
    private const string ColumnsMiddle = @" AS c
CROSS JOIN " + NoNewerColumn + @"
OUTER APPLY (
    SELECT
        vector_dimensions,
        vector_base_type_desc,
        generated_always_type,
        is_hidden,
        is_sparse,
        is_column_set,
        is_masked,
        encryption_type
    FROM ";

    /// <summary>欄位查詢的後半段，從第二個目錄檢視名稱之後接下去。</summary>
    private const string ColumnsTail = @" AS v
    WHERE v.object_id = c.object_id AND v.column_id = c.column_id
) AS newer
INNER JOIN sys.types AS t ON t.user_type_id = c.user_type_id
INNER JOIN sys.schemas AS ts ON ts.schema_id = t.schema_id
LEFT JOIN sys.xml_schema_collections AS xc
    ON c.xml_collection_id > 0 AND xc.xml_collection_id = c.xml_collection_id
LEFT JOIN sys.schemas AS xs ON xs.schema_id = xc.schema_id
LEFT JOIN sys.identity_columns AS ic
    ON ic.object_id = c.object_id AND ic.column_id = c.column_id
LEFT JOIN sys.indexes AS pk
    ON pk.object_id = c.object_id AND pk.is_primary_key = 1
LEFT JOIN sys.index_columns AS pkc
    ON pkc.object_id = c.object_id
   AND pkc.index_id = pk.index_id
   AND pkc.column_id = c.column_id
LEFT JOIN sys.default_constraints AS dc
    ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
LEFT JOIN sys.computed_columns AS cc
    ON cc.object_id = c.object_id AND cc.column_id = c.column_id
LEFT JOIN sys.extended_properties AS ep
    ON ep.class = 1
   AND ep.major_id = c.object_id
   AND ep.minor_id = c.column_id
   AND ep.name = 'MS_Description'
WHERE c.object_id = @objectId
ORDER BY c.column_id;";

    /// <summary>
    /// 第二層：物件自己的 <c>MS_Description</c>。
    /// </summary>
    /// <remarks>
    /// 說明放在第二層而不是跟著第四層的擴充屬性走，理由是<b>誰要看它</b>：
    /// 滑鼠停留提示只讀快取、不等查詢，而第四層要使用者主動打開結構才載入——
    /// 併在那裡的話，提示上的說明只有「剛好開過結構」的物件才有，
    /// 而畫面上看不出那個差別。
    ///
    /// 資料行的說明不走這一條，它跟著 <see cref="Columns"/> 的
    /// <c>LEFT JOIN</c> 一起回來：那是同一列多取一欄，不是多一次來回。
    /// 這一條問的是物件本身（<c>minor_id = 0</c>）。
    ///
    /// 從物件那一列接過去，沒有說明時仍有一列、值是 NULL；一列都沒有就是這個編號查無此物。
    /// 快取的物件清單指著已經卸除重建的編號時，其餘每一條查詢都只回空的，分不出「沒有」與「換了編號」。
    /// 用 <c>sys.all_objects</c> 是因為系統物件也問這一條。
    ///
    /// 只取 <c>MS_Description</c>。其餘擴充屬性一個都不會顯示在提示或預覽上，
    /// 撈回來只是讓每一次停留多付流量；要寫進指令碼的那一份仍由第四層的
    /// <see cref="ExtendedProperties"/> 整批取回。
    /// </remarks>
    public const string ObjectDescription = @"
SELECT CONVERT(nvarchar(max), ep.value) AS object_description
FROM sys.all_objects AS o
LEFT JOIN sys.extended_properties AS ep
    ON ep.class = 1
    AND ep.major_id = o.object_id
    AND ep.minor_id = 0
    AND ep.name = 'MS_Description'
WHERE o.object_id = @objectId;";

    /// <summary>
    /// 第四層：單一資料表的索引。
    /// </summary>
    /// <remarks>
    /// 一個索引有幾個欄位就有幾列，合併交給 <see cref="Model.SqlIndexInfo"/>。
    /// <c>type = 0</c> 是堆積，沒有索引名稱也沒有意義，直接排除。
    /// 排序把索引鍵欄位排在 INCLUDE 欄位前面：INCLUDE 欄位的 key_ordinal 是 0，
    /// 只依 key_ordinal 排會讓它們跑到最前面。
    ///
    /// <c>STATISTICS_NORECOMPUTE</c> 的來源是 <c>sys.stats.no_recompute</c>，
    /// 不在 <c>sys.indexes</c> 上——每個索引有一份同號的統計資料，鍵是
    /// <c>stats_id = index_id</c>。<c>DATA_COMPRESSION</c> 則在
    /// <c>sys.partitions</c>，只取第一個分割：其餘分割各自可以不同，
    /// 而那要寫成 <c>ON PARTITIONS (…)</c>，不是這一層能表達的。
    ///
    /// 四個 JOIN 都限制成最多一列（<c>stats_id</c>、<c>partition_number = 1</c>、
    /// <c>partition_ordinal = 1</c>、<c>unique_index_id</c>），不會讓每個資料行多出幾列。
    ///
    /// 引擎為了對齊分割而自己加進索引的分割資料行要排除：它的 <c>key_ordinal</c> 是 0、
    /// 又不算 <c>INCLUDE</c>，留著就會排在第一個索引鍵的前面。
    ///
    /// 資料行存放區（<c>type</c> 5、6）沒有鎖定選項，目錄檢視卻回 0；照抄會寫出
    /// 引擎不收的 <c>ALLOW_ROW_LOCKS = OFF</c>。
    /// </remarks>
    public const string Indexes = @"
SELECT
    i.index_id,
    i.name AS index_name,
    i.is_primary_key,
    i.is_unique,
    i.is_unique_constraint,
    i.type_desc,
    i.filter_definition,
    c.name AS column_name,
    ic.is_descending_key,
    ic.is_included_column,
    i.fill_factor,
    i.is_padded,
    i.ignore_dup_key,
    CASE WHEN i.type IN (5, 6) THEN NULL ELSE i.allow_row_locks END AS allow_row_locks,
    CASE WHEN i.type IN (5, 6) THEN NULL ELSE i.allow_page_locks END AS allow_page_locks,
    i.is_disabled,
    st.no_recompute,
    p.data_compression_desc,
    ds.name AS data_space_name,
    ds.type AS data_space_type,
    pc.name AS partition_column_name,
    kc.is_system_named
FROM sys.indexes AS i
INNER JOIN sys.index_columns AS ic
    ON ic.object_id = i.object_id AND ic.index_id = i.index_id
INNER JOIN sys.columns AS c
    ON c.object_id = ic.object_id AND c.column_id = ic.column_id
LEFT JOIN sys.stats AS st
    ON st.object_id = i.object_id AND st.stats_id = i.index_id
LEFT JOIN sys.partitions AS p
    ON p.object_id = i.object_id AND p.index_id = i.index_id AND p.partition_number = 1
LEFT JOIN sys.data_spaces AS ds
    ON ds.data_space_id = i.data_space_id
LEFT JOIN sys.index_columns AS pic
    ON pic.object_id = i.object_id AND pic.index_id = i.index_id AND pic.partition_ordinal = 1
LEFT JOIN sys.columns AS pc
    ON pc.object_id = pic.object_id AND pc.column_id = pic.column_id
LEFT JOIN sys.key_constraints AS kc
    ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
WHERE i.object_id = @objectId
  AND i.type <> 0
  AND i.name IS NOT NULL
  AND NOT (ic.partition_ordinal > 0 AND ic.key_ordinal = 0 AND ic.is_included_column = 0)
ORDER BY i.index_id, ic.is_included_column, ic.key_ordinal, ic.index_column_id;";

    /// <summary>
    /// 第四層：資料表本身的儲存位置與建立時的 SET 選項。
    /// </summary>
    /// <remarks>
    /// 資料表沒有自己的 <c>data_space_id</c>，那個值在它的叢集索引或堆積上
    /// （<c>index_id</c> 0 或 1）——所以要繞回 <c>sys.indexes</c>。
    ///
    /// <c>lob_data_space_id</c> 只有真的有 LOB 資料行時才不是 NULL，
    /// 而它正是 <c>TEXTIMAGE_ON</c> 的來源。判斷「這張表要不要寫
    /// <c>TEXTIMAGE_ON</c>」用它，不要自己掃資料行的型別：<c>xml</c>、CLR 型別
    /// 與 <c>varchar(max)</c> 都算，漏一種就是一份與來源不同的資料表。
    ///
    /// 兩個 <c>SET</c> 反推建立當時的值，而不是一律寫 <c>ON</c>：計算資料行、
    /// 篩選索引與索引檢視對它們的值有要求，一張在 <c>OFF</c> 之下建起來的資料表，
    /// 用 <c>ON</c> 重建可能直接失敗。
    ///
    /// <c>ANSI_NULLS</c> 在 <c>sys.tables.uses_ansi_nulls</c>；<c>QUOTED_IDENTIFIER</c>
    /// <b>不在任何一個目錄檢視上</b>，只問得到 <c>OBJECTPROPERTY</c>——
    /// <c>sys.tables</c> 沒有 <c>uses_quoted_identifier</c> 這一欄（那是
    /// <c>sys.sql_modules</c> 的欄位）。直接 SELECT 它會讓整條查詢變成
    /// <c>Invalid column name</c>，而那是 <c>DbException</c>，會被降級吃掉，
    /// 理由與 <see cref="NoNewerColumn"/> 相同，只是這一欄在哪一版都沒有，沒有退路可走。
    ///
    /// <c>CONVERT(bit, …)</c> 不能省：<c>OBJECTPROPERTY</c> 回傳 <c>int</c>，
    /// 讀取端要的是 <c>GetBoolean</c>，型別不合會丟 <c>InvalidCastException</c>——
    /// 那不是 <c>DbException</c>，接不住。跨連結伺服器時它在對方登入的預設資料庫裡
    /// 找 object_id，多半得到 NULL，讀取端的 fallback 是 <c>true</c>，
    /// 也就是絕大多數資料表的值。
    ///
    /// 系統設定版本與種類的旗標從 <c>no_newer_table</c> 那條退路讀，見 <see cref="NoVector"/>。
    /// 堆積的壓縮也在這裡：它不是索引，<see cref="Indexes"/> 那一條列不出來。
    /// </remarks>
    public const string TableStorage = @"
SELECT
    ds.name AS filegroup_name,
    ds.type AS filegroup_type,
    lob.name AS lob_filegroup_name,
    t.uses_ansi_nulls,
    pc.name AS partition_column_name,
    CONVERT(bit, OBJECTPROPERTY(t.object_id, 'IsQuotedIdentOn')) AS uses_quoted_identifier,
    heap.data_compression_desc AS heap_compression,
    hs.name AS history_schema_name,
    ht.name AS history_table_name,
    newer.history_retention_period,
    newer.history_retention_period_unit_desc,
    CASE
        WHEN newer.is_memory_optimized = 1 THEN N'MEMORY_OPTIMIZED'
        WHEN newer.is_filetable = 1 THEN N'FILETABLE'
        WHEN newer.is_external = 1 THEN N'EXTERNAL'
        WHEN newer.is_node = 1 THEN N'NODE'
        WHEN newer.is_edge = 1 THEN N'EDGE'
        WHEN newer.ledger_type > 0 THEN N'LEDGER'
    END AS special_form,
    CONVERT(bit, CASE WHEN newer.temporal_type = 1 OR newer.ledger_type = 1 OR newer.is_external = 1 THEN 0 ELSE 1 END)
        AS accepts_constraints
FROM sys.tables AS t
CROSS JOIN (
    SELECT
        CONVERT(tinyint, NULL) AS temporal_type,
        CONVERT(int, NULL) AS history_table_id,
        CONVERT(int, NULL) AS history_retention_period,
        CONVERT(nvarchar(10), NULL) AS history_retention_period_unit_desc,
        CONVERT(bit, NULL) AS is_memory_optimized,
        CONVERT(bit, NULL) AS is_filetable,
        CONVERT(bit, NULL) AS is_external,
        CONVERT(bit, NULL) AS is_node,
        CONVERT(bit, NULL) AS is_edge,
        CONVERT(tinyint, NULL) AS ledger_type
) AS no_newer_table
OUTER APPLY (
    SELECT
        temporal_type,
        history_table_id,
        history_retention_period,
        history_retention_period_unit_desc,
        is_memory_optimized,
        is_filetable,
        is_external,
        is_node,
        is_edge,
        ledger_type
    FROM sys.tables AS v
    WHERE v.object_id = t.object_id
) AS newer
LEFT JOIN sys.tables AS ht ON ht.object_id = newer.history_table_id
LEFT JOIN sys.schemas AS hs ON hs.schema_id = ht.schema_id
LEFT JOIN sys.indexes AS i
    ON i.object_id = t.object_id AND i.index_id IN (0, 1)
LEFT JOIN sys.partitions AS heap
    ON heap.object_id = i.object_id AND heap.index_id = i.index_id AND i.index_id = 0 AND heap.partition_number = 1
LEFT JOIN sys.data_spaces AS ds
    ON ds.data_space_id = i.data_space_id
LEFT JOIN sys.data_spaces AS lob
    ON lob.data_space_id = t.lob_data_space_id
LEFT JOIN sys.index_columns AS pic
    ON pic.object_id = i.object_id AND pic.index_id = i.index_id AND pic.partition_ordinal = 1
LEFT JOIN sys.columns AS pc
    ON pc.object_id = pic.object_id AND pc.column_id = pic.column_id
WHERE t.object_id = @objectId;";

    /// <summary>第四層：資料表型別只問得到種類；它沒有檔案群組，也沒有 SET 選項。</summary>
    /// <remarks>記憶體最佳化的旗標要 SQL Server 2014 才有，讀法見 <see cref="NoVector"/>。</remarks>
    public const string TableTypeForm = @"
SELECT CASE WHEN newer.is_memory_optimized = 1 THEN N'MEMORY_OPTIMIZED' END AS special_form
FROM sys.table_types AS t
CROSS JOIN (
    SELECT CONVERT(bit, NULL) AS is_memory_optimized
) AS no_newer_table
OUTER APPLY (
    SELECT is_memory_optimized
    FROM sys.table_types AS v
    WHERE v.user_type_id = t.user_type_id
) AS newer
WHERE t.type_table_object_id = @objectId;";

    /// <summary>第四層：資料行上的動態資料遮罩與 Always Encrypted。</summary>
    /// <remarks>
    /// <c>sys.masked_columns</c> 與 <c>sys.column_encryption_keys</c> 都從 SQL Server 2016 起才有，
    /// 整個檢視不存在時沒有 <see cref="NoVector"/> 那條退路可走，所以先問在不在，在才用動態 SQL 讀。
    /// 不在時仍要交出一份空的結果集：同一批查詢依位置對應，少一份後面全部對錯。
    ///
    /// <c>OPENQUERY</c> 收不下動態 SQL，因此這一條只在本機目錄上問；連結伺服器上知道有
    /// （<c>is_protected</c>）而不知道內容，指令碼會寫明。
    /// </remarks>
    public const string ColumnProtections = @"
IF EXISTS (SELECT 1 FROM sys.all_views AS v WHERE v.name = N'masked_columns' AND v.schema_id = 4)
    EXEC sp_executesql N'
SELECT
    c.name,
    m.masking_function,
    k.name AS key_name,
    c.encryption_type_desc,
    c.encryption_algorithm_name
FROM sys.columns AS c
LEFT JOIN sys.masked_columns AS m
    ON m.object_id = c.object_id AND m.column_id = c.column_id AND m.is_masked = 1
LEFT JOIN sys.column_encryption_keys AS k
    ON k.column_encryption_key_id = c.column_encryption_key_id
WHERE c.object_id = @objectId AND (m.column_id IS NOT NULL OR k.column_encryption_key_id IS NOT NULL);',
        N'@objectId int', @objectId;
ELSE
    SELECT NULL WHERE 1 = 0;";

    /// <summary>第四層：單一資料表向外參考的外來鍵；複合鍵會有多列。</summary>
    /// <remarks><c>is_disabled</c> 一定要取，理由見 <see cref="CheckConstraints"/>。</remarks>
    public const string ForeignKeys = @"
SELECT
    fk.name AS foreign_key_name,
    rs.name AS referenced_schema_name,
    ro.name AS referenced_object_name,
    pc.name AS column_name,
    rc.name AS referenced_column_name,
    fk.delete_referential_action_desc,
    fk.update_referential_action_desc,
    fk.is_disabled,
    fk.is_not_for_replication,
    fk.is_system_named
FROM sys.foreign_keys AS fk
INNER JOIN sys.foreign_key_columns AS fkc
    ON fkc.constraint_object_id = fk.object_id
INNER JOIN sys.columns AS pc
    ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
INNER JOIN sys.columns AS rc
    ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
INNER JOIN sys.objects AS ro
    ON ro.object_id = fk.referenced_object_id
INNER JOIN sys.schemas AS rs
    ON rs.schema_id = ro.schema_id
WHERE fk.parent_object_id = @objectId
ORDER BY fk.name, fkc.constraint_column_id;";

    /// <summary>
    /// 第四層：掛在單一資料表上的觸發程序。
    /// </summary>
    /// <remarks>
    /// 定義走 <c>sys.sql_modules</c> 的 <c>LEFT JOIN</c> 而不是 <c>OBJECT_DEFINITION</c>：
    /// 那是本機函式，加不了限定字，跨到連結伺服器時會在對方登入的預設資料庫裡
    /// 找 object_id——與模組定義那一條同一個理由。加密的觸發程序那一欄是 NULL，
    /// 讀取端據此整個跳過；型別代碼一起帶回來，分得出 CLR 觸發程序（<c>TA</c>）
    /// 是根本沒有 T-SQL 本文。
    ///
    /// <c>parent_class = 1</c> 只收掛在物件上的那些；掛在資料庫或伺服器上的
    /// DDL 觸發程序不屬於任何一張資料表。
    /// </remarks>
    public const string Triggers = @"
SELECT
    tr.name AS trigger_name,
    m.definition,
    tr.is_disabled,
    tr.type
FROM sys.triggers AS tr
LEFT JOIN sys.sql_modules AS m ON m.object_id = tr.object_id
WHERE tr.parent_id = @objectId
  AND tr.parent_class = 1
  AND tr.is_ms_shipped = 0
ORDER BY tr.name;";

    /// <summary>
    /// 一個掛在別人身上的物件（條件約束、觸發程序）的父物件與它自己的種類（第三層）。
    /// </summary>
    /// <remarks>
    /// 兩條路徑要它，問的卻是同一件事，所以只有一份查詢：條件約束的定義不在它自己身上
    /// （<c>DEFAULT</c> 的運算式、<c>CHECK</c> 的條件、主索引鍵與外來鍵的資料行都寫在
    /// 父物件的第四層裡），而物件總管把條件約束與觸發程序畫在父物件底下的資料夾裡。
    ///
    /// 前四欄的順序與 <see cref="SqlMetadataReader.ReadObject"/> 一致，直接共用同一份對應。
    /// <c>sys.objects</c> 上的條件約束沒有自己的 <c>schema_id</c>（它跟著父物件走），
    /// 所以結構描述要從父物件那一列取；接到條件約束自己那一列的話，
    /// 拿到的會是一個看起來完全正常、卻不是它所在的結構描述。
    ///
    /// 第五欄是<b>子物件自己</b>的型別代碼：四種條件約束共用一個
    /// <see cref="Model.SqlObjectKind.Constraint"/>，而它們在物件總管上是四個不同的資料夾。
    /// 第六欄只有 <c>DEFAULT</c> 答得出來——它掛在資料行底下，不在資料表底下，
    /// 少了這個名稱就指不到那個節點。<c>LEFT JOIN</c> 因此是必要的：
    /// 其餘種類在那兩張表上接不到列，欄位是 NULL，正好是要的結果。
    ///
    /// 父物件是<b>資料表型別</b>時，<c>sys.objects</c> 上那一列是內部物件，名稱是
    /// <c>TT_型別名_雜湊</c>；名稱與結構描述要改從 <c>sys.table_types</c> 取，與搜尋索引
    /// 收錄資料表型別的那一段同一個來源。照 <c>sys.objects</c> 取的症狀是資料表型別上的
    /// 主索引鍵與 <c>CHECK</c> 在物件總管上一律找不到，連退回父物件都退不到。
    /// </remarks>
    public const string ObjectParent = @"
SELECT
    p.object_id,
    s.name AS schema_name,
    COALESCE(tt.name, p.name) AS object_name,
    p.type,
    c.type AS child_type,
    col.name AS column_name
FROM sys.objects AS c
INNER JOIN sys.objects AS p ON p.object_id = c.parent_object_id
LEFT JOIN sys.table_types AS tt ON tt.type_table_object_id = p.object_id
INNER JOIN sys.schemas AS s ON s.schema_id = COALESCE(tt.schema_id, p.schema_id)
LEFT JOIN sys.default_constraints AS dc ON dc.object_id = c.object_id
LEFT JOIN sys.columns AS col
    ON col.object_id = dc.parent_object_id AND col.column_id = dc.parent_column_id
WHERE c.object_id = @objectId;";

    /// <summary>
    /// 第四層：單一資料表上的 <c>CHECK</c> 條件約束。
    /// </summary>
    /// <remarks>
    /// <c>is_disabled</c> 一定要取。停用的條件約束在重建出來的資料表上如果變成
    /// 啟用的，那張表會開始擋掉來源允許的資料——而那是在資料匯入到一半才發現的
    /// 那種差異。
    ///
    /// <c>parent_column_id</c> 是 0 時代表寫在資料表層級而不是某個資料行上；
    /// <c>LEFT JOIN</c> 因此接不到列，資料行名稱是 NULL，正好是要的結果。
    /// </remarks>
    public const string CheckConstraints = @"
SELECT
    cc.name AS constraint_name,
    cc.definition,
    cc.is_disabled,
    cc.is_not_for_replication,
    cc.is_system_named,
    c.name AS column_name
FROM sys.check_constraints AS cc
LEFT JOIN sys.columns AS c
    ON c.object_id = cc.parent_object_id AND c.column_id = cc.parent_column_id
WHERE cc.parent_object_id = @objectId
ORDER BY cc.name;";

    /// <summary>
    /// 第四層：單一資料表上的擴充屬性，含資料行、索引與條件約束三層。
    /// </summary>
    /// <remarks>
    /// <c>value</c> 在伺服器端就 <c>CONVERT</c> 成字串：那一欄是 <c>sql_variant</c>，
    /// 用 <c>GetValue</c> 收到的是裝箱的原生型別，而下游要的一律是寫進指令碼的那串字。
    /// 與序列的界限值同一個理由。
    ///
    /// 三段 <c>UNION</c> 對應三種掛法，而它們的 <c>major_id</c> 根本不是同一個東西：
    /// 資料表與資料行掛在資料表自己身上（<c>class = 1</c>，<c>minor_id</c> 是
    /// <c>column_id</c>，0 代表資料表本身）；索引是 <c>class = 7</c>，
    /// <c>minor_id</c> 是 <c>index_id</c>；條件約束則掛在<b>條件約束自己</b>的
    /// object_id 上，所以要從 <c>parent_object_id</c> 回頭找。少掉第三段的症狀是
    /// 條件約束上的說明安靜地消失。
    ///
    /// <c>level</c> 這一欄是本查詢自己編的號，不是目錄檢視上的欄位；排序也照它走，
    /// 讓資料表的說明排在資料行前面——與 SSMS 的輸出順序一致。
    /// </remarks>
    public const string ExtendedProperties = @"
SELECT level, property_name, property_value, minor_id, target_name
FROM (
    SELECT
        CONVERT(int, CASE WHEN ep.minor_id = 0 THEN 0 ELSE 1 END) AS level,
        ep.name AS property_name,
        CONVERT(nvarchar(max), ep.value) AS property_value,
        ep.minor_id,
        c.name AS target_name
    FROM sys.extended_properties AS ep
    LEFT JOIN sys.columns AS c
        ON c.object_id = ep.major_id AND c.column_id = ep.minor_id
    WHERE ep.class = 1 AND ep.major_id = @objectId
    UNION ALL
    SELECT
        2 AS level,
        ep.name AS property_name,
        CONVERT(nvarchar(max), ep.value) AS property_value,
        ep.minor_id,
        i.name AS target_name
    FROM sys.extended_properties AS ep
    INNER JOIN sys.indexes AS i
        ON i.object_id = ep.major_id AND i.index_id = ep.minor_id
    WHERE ep.class = 7 AND ep.major_id = @objectId
    UNION ALL
    SELECT
        3 AS level,
        ep.name AS property_name,
        CONVERT(nvarchar(max), ep.value) AS property_value,
        0 AS minor_id,
        o.name AS target_name
    FROM sys.extended_properties AS ep
    INNER JOIN sys.objects AS o
        ON o.object_id = ep.major_id
    WHERE ep.class = 1
      AND ep.minor_id = 0
      AND o.parent_object_id = @objectId
      AND o.type IN ('C', 'D', 'F', 'PK', 'UQ')
) AS properties
ORDER BY level, minor_id, target_name, property_name;";

    /// <summary>第二層：單一模組的參數。</summary>
    /// <remarks><c>vector</c> 的維度與基底型別讀法見 <see cref="NoVector"/>。</remarks>
    public const string Parameters = ParametersHead + "sys.parameters" + ParametersMiddle + "sys.parameters" + ParametersTail;

    /// <summary>第二層：系統模組的參數。</summary>
    /// <remarks>
    /// <c>sp_executesql</c> 這一類的參數只在 <c>sys.all_parameters</c> 上；兩條只差目錄檢視，
    /// 分開的理由與 <see cref="SystemColumns"/> 相同。
    /// </remarks>
    public const string SystemParameters =
        ParametersHead + "sys.all_parameters" + ParametersMiddle + "sys.all_parameters" + ParametersTail;

    /// <summary>某個結構描述底下的模組該問哪一條參數查詢；規則與 <see cref="ColumnsFor"/> 相同。</summary>
    public static string ParametersFor(string? schemaName)
    {
        return SqlSystemSchemas.IsSystem(schemaName) ? SystemParameters : Parameters;
    }

    private const string ParametersHead = @"
SELECT
    p.parameter_id,
    p.name AS parameter_name,
    t.name AS type_name,
    p.max_length,
    p.precision,
    p.scale,
    p.is_output,
    vec.vector_dimensions,
    vec.vector_base_type_desc,
    CASE WHEN t.is_user_defined = 1 THEN ts.name END AS type_schema_name,
    t.is_table_type
FROM ";

    private const string ParametersMiddle = @" AS p
CROSS JOIN " + NoVector + @"
OUTER APPLY (
    SELECT vector_dimensions, vector_base_type_desc
    FROM ";

    private const string ParametersTail = @" AS v
    WHERE v.object_id = p.object_id AND v.parameter_id = p.parameter_id
) AS vec
INNER JOIN sys.types AS t ON t.user_type_id = p.user_type_id
INNER JOIN sys.schemas AS ts ON ts.schema_id = t.schema_id
WHERE p.object_id = @objectId
ORDER BY p.parameter_id;";

    /// <summary>第三層：模組的型別代碼與定義本文。</summary>
    /// <remarks>
    /// 讀 <c>sys.sql_modules</c> 而不是 <c>OBJECT_DEFINITION</c>，雖然兩者讀的是
    /// 同一欄：那是本機函式，加不了限定字，跨到連結伺服器時會在<b>對方登入的
    /// 預設資料庫</b>裡找 object_id，於是拿到另一個資料庫裡剛好同號的那個物件的
    /// 定義——而畫面上看不出來。目錄檢視則跟著 <see cref="SqlCatalogQualifier"/> 走。
    ///
    /// 型別代碼一起帶回來，才分得出 <c>definition</c> 為什麼是 NULL：T-SQL 模組是加密或
    /// 沒有 <c>VIEW DEFINITION</c> 權限，CLR 與擴充預存程序則根本沒有 T-SQL 本文
    /// （<c>sys.sql_modules</c> 沒有那一列，所以是 <c>LEFT JOIN</c>）。問的是這一次查到的
    /// 物件本身，不靠呼叫端手上那份 <c>SqlObjectInfo</c> 從哪條路建出來。
    /// </remarks>
    public const string Definition = DefinitionHead + "sys.objects" + DefinitionMiddle + "sys.sql_modules" + DefinitionTail;

    /// <summary>第三層：系統模組的型別代碼與定義本文。</summary>
    /// <remarks>
    /// 系統物件與它們的本文只在 <c>sys.all_objects</c>／<c>sys.all_sql_modules</c> 上；
    /// 拿使用者那兩個去問 <c>sp_help</c> 一列都沒有，預覽便把原因說成加密或沒有權限。
    /// 分開的理由與 <see cref="SystemColumns"/> 相同。
    /// </remarks>
    public const string SystemDefinition =
        DefinitionHead + "sys.all_objects" + DefinitionMiddle + "sys.all_sql_modules" + DefinitionTail;

    /// <summary>某個結構描述底下的模組該問哪一條定義查詢；規則與 <see cref="ColumnsFor"/> 相同。</summary>
    public static string DefinitionFor(string? schemaName)
    {
        return SqlSystemSchemas.IsSystem(schemaName) ? SystemDefinition : Definition;
    }

    private const string DefinitionHead = @"
SELECT
    o.type,
    m.definition
FROM ";

    private const string DefinitionMiddle = @" AS o
LEFT JOIN ";

    private const string DefinitionTail = @" AS m ON m.object_id = o.object_id
WHERE o.object_id = @objectId;";

    /// <summary>
    /// 第三層：同義字指向的物件。
    /// </summary>
    /// <remarks>
    /// 同義字沒有 <c>sys.sql_modules</c> 的列，<c>OBJECT_DEFINITION</c> 對它一律
    /// 回傳 NULL——這一欄就是它的定義。取回來之後由
    /// <see cref="SqlAssist.Metadata.Formatting.SqlCatalogScript.ForSynonym"/> 組成 <c>CREATE SYNONYM</c>。
    ///
    /// <c>base_object_name</c> 存的是已經加好方括號的多段式名稱，而且不保證指得到
    /// 存在的物件：同義字可以指向一個還沒建立、甚至在別台伺服器上的東西。
    /// 因此這裡不 JOIN 回 <c>sys.objects</c>——那會讓一個完全合法的同義字查不到定義。
    /// </remarks>
    public const string SynonymBase = @"
SELECT sn.base_object_name
FROM sys.synonyms AS sn
WHERE sn.object_id = @objectId;";

    /// <summary>
    /// 第三層：序列的界限、循環與快取設定。
    /// </summary>
    /// <remarks>
    /// 四個界限值在 <c>sys.sequences</c> 裡是 <c>sql_variant</c>，實際型別隨序列
    /// 自己的型別而變。在伺服器端 <c>CONVERT</c> 成字串再讀：用
    /// <c>IDataRecord.GetValue</c> 收 <c>sql_variant</c> 拿到的是裝箱的原生型別，
    /// 一個 <c>decimal(38,0)</c> 的序列會讓任何一種整數轉型當場溢位，
    /// 而那一整份中繼資料會被降級成「這一輪沒有資料」。
    ///
    /// <c>current_value</c> 刻意不取：它每取一次號就變，而這裡要的是定義。
    /// </remarks>
    public const string Sequence = @"
SELECT
    t.name AS type_name,
    s.precision,
    s.scale,
    CONVERT(nvarchar(64), s.start_value) AS start_value,
    CONVERT(nvarchar(64), s.increment) AS increment,
    CONVERT(nvarchar(64), s.minimum_value) AS minimum_value,
    CONVERT(nvarchar(64), s.maximum_value) AS maximum_value,
    s.is_cycling,
    s.is_cached,
    s.cache_size
FROM sys.sequences AS s
INNER JOIN sys.types AS t ON t.user_type_id = s.user_type_id
WHERE s.object_id = @objectId;";
}
