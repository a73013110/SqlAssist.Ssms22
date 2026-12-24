using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SqlAssist.Core.Parsing;
using SqlAssist.Core.Scripting;
using SqlAssist.Metadata.Formatting;

namespace SqlAssist.Metadata.Model;

/// <summary>
/// 物件的完整結構：第二層的欄位與參數，加上只有結構面板才需要的索引與外來鍵。
/// </summary>
/// <remarks>
/// 索引與外來鍵刻意不放進 <see cref="SqlObjectDetail"/>：第二層在按鍵路徑上，
/// 使用者輸入 <c>a.</c> 要的是欄位清單，為此多付兩次查詢並不值得。
/// 這一層只有使用者主動打開結構面板時才載入，那時等得起。
/// </remarks>
public sealed class SqlObjectStructure
{
    private static readonly SqlIndexInfo[] NoIndexes = Array.Empty<SqlIndexInfo>();
    private static readonly SqlForeignKeyInfo[] NoForeignKeys = Array.Empty<SqlForeignKeyInfo>();
    private static readonly SqlExtendedProperty[] NoExtendedProperties = Array.Empty<SqlExtendedProperty>();
    private static readonly SqlCheckConstraint[] NoCheckConstraints = Array.Empty<SqlCheckConstraint>();
    private static readonly SqlTriggerInfo[] NoTriggers = Array.Empty<SqlTriggerInfo>();
    private static readonly SqlColumnProtection[] NoColumnProtections = Array.Empty<SqlColumnProtection>();

    public SqlObjectStructure(
        SqlObjectDetail detail,
        IReadOnlyList<SqlIndexInfo>? indexes = null,
        IReadOnlyList<SqlForeignKeyInfo>? foreignKeys = null,
        IReadOnlyList<SqlExtendedProperty>? extendedProperties = null,
        IReadOnlyList<SqlCheckConstraint>? checkConstraints = null,
        SqlTableStorage? storage = null,
        IReadOnlyList<SqlTriggerInfo>? triggers = null,
        bool structureUnavailable = false,
        bool structurePending = false,
        SqlObjectStructure? parent = null)
    {
        Detail = detail ?? throw new ArgumentNullException(nameof(detail));
        Indexes = indexes ?? NoIndexes;
        ForeignKeys = foreignKeys ?? NoForeignKeys;
        ExtendedProperties = extendedProperties ?? NoExtendedProperties;
        CheckConstraints = checkConstraints ?? NoCheckConstraints;
        Storage = storage ?? SqlTableStorage.None;
        Triggers = triggers ?? NoTriggers;
        IsStructureUnavailable = structureUnavailable;
        IsStructurePending = structurePending;
        Parent = parent;
    }

    public SqlObjectDetail Detail { get; }

    public SqlObjectInfo Object => Detail.Object;

    public IReadOnlyList<SqlColumnInfo> Columns => Detail.Columns;

    public IReadOnlyList<SqlParameterInfo> Parameters => Detail.Parameters;

    public string? Definition => Detail.Definition;

    /// <summary>物件自己的 <c>MS_Description</c>；第二層就帶回來了，見
    /// <see cref="SqlObjectDetail.Description"/>。</summary>
    public string? Description => Detail.Description;

    public IReadOnlyList<SqlIndexInfo> Indexes { get; }

    public IReadOnlyList<SqlForeignKeyInfo> ForeignKeys { get; }

    /// <summary>資料表、資料行、索引與條件約束上的擴充屬性。</summary>
    /// <remarks>
    /// 與索引、外來鍵同屬第四層：只有使用者主動打開結構或要一份指令碼時才載入。
    /// 併進按鍵路徑上的第二層等於讓每一次輸入 <c>a.</c> 多付一次查詢，
    /// 而建議清單一個字都用不到它。
    /// </remarks>
    public IReadOnlyList<SqlExtendedProperty> ExtendedProperties { get; }

    /// <summary>資料表上的 CHECK 條件約束。</summary>
    public IReadOnlyList<SqlCheckConstraint> CheckConstraints { get; }

    /// <summary>資料表本身的儲存位置與建立當時的 SET 選項；查不到時每個欄位都是「沒有」。</summary>
    public SqlTableStorage Storage { get; }

    /// <summary>資料行上的遮罩與加密；只列有的那幾行。</summary>
    public IReadOnlyList<SqlColumnProtection> ColumnProtections { get; init; } = NoColumnProtections;

    /// <summary>掛在這張資料表上的觸發程序。</summary>
    public IReadOnlyList<SqlTriggerInfo> Triggers { get; }

    /// <summary>第四層查詢失敗，索引以下的每一族都只是「還沒問到」而不是「沒有」。</summary>
    /// <remarks>
    /// 與「查詢成功卻一列都沒有回來」必須分得開：後者是常態，答案就是沒有；
    /// 這一個是查詢本身失敗，而空的清單在這時候是<b>錯的答案</b>。混成同一件事的
    /// 症狀是一張有五個索引的資料表被重建成沒有索引的資料表，而畫面上看不出來。
    /// </remarks>
    public bool IsStructureUnavailable { get; }

    /// <summary>只有第二層、第四層仍在載入；不能讓「複製全部」把部分結構當成完整 DDL。</summary>
    public bool IsStructurePending { get; }

    /// <summary>
    /// 條件約束所屬的那張資料表的結構；其餘種類一律為 null。
    /// </summary>
    /// <remarks>
    /// 條件約束身上沒有自己的定義——<c>DEFAULT</c> 的運算式在資料行上，<c>CHECK</c>
    /// 的條件、鍵的資料行與外來鍵的參照都在父物件的第四層裡。接一份父物件的結構
    /// 而不是為條件約束另外寫一組目錄查詢，換到的是兩件事：那些欄位只有一份查詢與
    /// 一份排版，而使用者開了同一張表上的第二個條件約束時不必再問一次伺服器
    /// （父物件的結構本來就有快取）。
    /// </remarks>
    public SqlObjectStructure? Parent { get; }

    /// <summary>
    /// 在這一份結構上找出名為 <paramref name="name"/> 的條件約束。
    /// </summary>
    /// <remarks>
    /// 名稱以不分大小寫比對：條件約束的名稱在資料庫裡是識別碼，而識別碼的比對
    /// 由定序決定，預設不分大小寫。分大小寫的症狀是使用者從清單點進來的那一個
    /// 突然「在這張表上找不到」。
    ///
    /// 四種依成本排序：<c>CHECK</c> 與索引通常是個位數，資料行則可能上百個。
    /// </remarks>
    public SqlConstraintMatch FindConstraint(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return SqlConstraintMatch.None;
        }

        foreach (var check in CheckConstraints)
        {
            if (Matches(check.Name, name))
            {
                return SqlConstraintMatch.ForCheck(check);
            }
        }

        foreach (var index in Indexes)
        {
            if ((index.IsPrimaryKey || index.IsUniqueConstraint) && Matches(index.Name, name))
            {
                return SqlConstraintMatch.ForKey(index);
            }
        }

        foreach (var foreignKey in ForeignKeys)
        {
            if (Matches(foreignKey.Name, name))
            {
                return SqlConstraintMatch.ForForeignKey(foreignKey);
            }
        }

        foreach (var column in Columns)
        {
            if (Matches(column.Script.DefaultConstraintName, name))
            {
                return SqlConstraintMatch.ForDefault(column);
            }
        }

        return SqlConstraintMatch.None;
    }

    private static bool Matches(string? candidate, string name) =>
        !string.IsNullOrEmpty(candidate) && string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>主索引鍵；沒有時為 null。</summary>
    public SqlIndexInfo? PrimaryKey
    {
        get
        {
            foreach (var index in Indexes)
            {
                if (index.IsPrimaryKey)
                {
                    return index;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// 這一份結構夠不夠組出可以執行的指令碼。
    /// </summary>
    /// <remarks>
    /// 與種類層級的 <see cref="SqlObjectKinds.HasExecutableScript"/> 配成一對：
    /// 那一條回答「這一類寫得出來嗎」，這一條回答「這一次的資料夠嗎」。
    ///
    /// 查詢成功卻一列都沒有回來不是例外情形。物件清單是快取的，物件可能在那之後
    /// 被卸除；而中繼資料的可見度是照權限過濾的——權限被收回時 <c>sys.columns</c>
    /// 只是少幾列，不會報錯。查詢真的失敗（連不上、逾時、語法不合）在
    /// <c>SqlMetadataCatalog.TryLoad</c> 就降級成 <c>null</c>，根本走不到這裡。
    ///
    /// 兩道都過才組指令碼，任何一道不過就整段換成註解。半份指令碼是最糟的結果：
    /// 少了欄位的 <c>CREATE TABLE</c> 只剩一對空括號，卻仍然貼得上去——
    /// 與 <c>SELECT *</c> 不做部分展開是同一條理由。
    /// </remarks>
    public bool CanBuildExecutableScript => CheckAvailability() == ScriptAvailability.Ready;

    /// <summary>
    /// 組出可以直接執行的完整指令碼。
    /// </summary>
    /// <remarks>
    /// 排版整個交給 <see cref="TSqlScriptRenderer"/>：全擴充只有那一份組
    /// <c>CREATE TABLE</c> 的地方，同一張資料表在預覽裡與按下 F12 之後才會一樣。
    /// 留在這裡的是「這一次的資料夠不夠」與「不夠時要說什麼」，那兩件事只有
    /// 這個型別答得出來。
    /// </remarks>
    public string BuildScript(SqlScriptContext context) =>
        TSqlScriptRenderer.Default.Render(this, context);

    /// <summary>
    /// 資料不齊時的輸出；齊全時回傳 <c>false</c> 且不產生任何文字。
    /// </summary>
    /// <remarks>
    /// 由 <see cref="TSqlScriptRenderer"/> 在組任何東西之前先問。半份指令碼是最糟的
    /// 結果：少了欄位的 <c>CREATE TABLE</c> 只剩一對空括號，卻仍然貼得上去。
    /// </remarks>
    internal bool TryBuildUnavailableScript(out string script)
    {
        switch (CheckAvailability())
        {
            // 寫不出 T-SQL 的種類（現在只剩認不出來的那些）只給一段給人看的摘要。
            // 那份文字貼在唯讀的預覽窗格裡沒有問題，要拿去執行的 F12 那一端會再
            // 把它整段註解掉。
            case ScriptAvailability.UnscriptableKind:
                script = Detail.BuildPreview();
                return true;

            // 指令碼宣告的東西不經過 OBJECT_DEFINITION，也不經過目錄檢視，
            // 底下那兩種說法對它都是錯的——使用者會去查加密與 VIEW DEFINITION
            // 權限，而它從來不經過那兩關。
            case ScriptAvailability.MissingDefinition when Object.Kind.IsScriptDeclared():
                script = BuildUnavailableScript(StructureText.MissingDeclaration, StructureText.ReasonDeclarationMoved);
                return true;

            // 檢視同時是模組也有欄位。定義取不到時原本會掉進 CREATE TABLE 那一支，
            // 於是一個檢視被寫成一張資料表——那不只是排版難看，是指令碼在說謊：
            // 照著執行會多出一張同名的資料表。
            //
            // 缺定義的原因分兩種說法，因為兩種物件的定義根本不從同一個地方來：
            // 說錯的話使用者會去查加密與 VIEW DEFINITION 權限，而同義字的定義
            // 從來不經過那兩關。
            // CLR 物件與擴充預存程序根本沒有 T-SQL 本文，加密與權限兩種說法對它們都是錯的。
            // 認的是這一次查到的型別代碼，所以不論物件描述從建議清單、SQL Search 還是
            // 父物件來，說法都一樣。
            case ScriptAvailability.MissingDefinition when !Detail.Implementation.HasTransactSqlBody():
                script = BuildUnavailableScript(
                    StructureText.MissingDefinition,
                    Detail.Implementation == SqlObjectImplementation.Extended
                        ? StructureText.ReasonExtendedDefinition
                        : StructureText.ReasonClrDefinition);
                return true;

            case ScriptAvailability.MissingDefinition:
                script = Object.Kind.HasSynthesizedDefinition()
                    ? BuildUnavailableScript(StructureText.MissingDefinition, StructureText.ReasonSynthesizedDefinition)
                    : BuildUnavailableScript(StructureText.MissingDefinition, StructureText.ReasonModuleDefinition);
                return true;

            // 條件約束寫的是 ALTER TABLE，而那句話裡的每一個字都來自父物件：
            // 父物件讀不到時猜不出資料表名稱，猜出來的那一句還貼得上去。
            case ScriptAvailability.MissingConstraintParent:
                script = BuildUnavailableScript(StructureText.MissingParentStructure, StructureText.ReasonConstraintParent);
                return true;

            // 父物件讀得到、上面卻沒有這個名字：名稱是使用者從清單點進來的，
            // 說「沒有指令碼」會讓他去查權限，而這裡要查的是它還在不在。
            case ScriptAvailability.ConstraintNotFound:
                script = BuildUnavailableScript(StructureText.MissingDefinition, StructureText.ReasonConstraintNotFound);
                return true;

            // 一個欄位都沒有時組出來的是一對空括號，而那仍然是一段貼得上去的
            // CREATE TABLE：執行下去建出一張沒有欄位的資料表，比什麼都不做糟。
            case ScriptAvailability.MissingColumns:
                script = BuildUnavailableScript(StructureText.MissingColumns, StructureText.ReasonNoColumns);
                return true;

            // 這一種與上面那一種相反：查詢本身失敗了，所以空的索引清單不是答案。
            // 照樣寫出 CREATE TABLE 的話會建出一張少了索引、條件約束與觸發程序的
            // 資料表，而它仍然貼得上去——與少了欄位的那一種同一條理由。
            case ScriptAvailability.IncompleteStructure:
                script = BuildUnavailableScript(StructureText.MissingIndexes, StructureText.ReasonIndexQueryFailed);
                return true;

            // 原因只有一個，所以說死、不給選項：名稱與運算式在同一列回來，物件在讀取之間
            // 被改掉只會讓那一列消失或換成新的運算式，不會剩下一個 NULL。伺服器只在這個
            // 登入沒有 VIEW DEFINITION 時把運算式遮掉，名稱照樣給。
            // 每一項都列出來：上百個欄位的摘要裡看不出是哪一欄少了 DEFAULT。
            case ScriptAvailability.MissingExpressions:
                script = BuildUnavailableScript(StructureText.MissingExpressions, StructureText.ReasonExpressions, MaskedExpressions());
                return true;

            case ScriptAvailability.StructurePending:
                script = BuildUnavailableScript(StructureText.MissingStructure, StructureText.ReasonStructurePending);
                return true;
        }

        script = string.Empty;
        return false;
    }

    /// <remarks>
    /// 判斷只有這一份，<see cref="CanBuildExecutableScript"/> 與
    /// <see cref="BuildScript"/> 都問它。分成兩份的症狀是屬性說寫得出來、
    /// 組出來的卻是一段註解，而那種不一致沒有任何徵兆。
    /// </remarks>
    private ScriptAvailability CheckAvailability()
    {
        if (!Object.Kind.HasExecutableScript())
        {
            return ScriptAvailability.UnscriptableKind;
        }

        // 條件約束的每一個欄位都住在父物件的第四層裡，所以「資料夠不夠」問的是那一份：
        // 父物件的結構不齊時照樣寫出 ALTER TABLE，指的會是一張與來源不同的資料表。
        if (Object.Kind == SqlObjectKind.Constraint)
        {
            return Parent is not { } parent || parent.CheckAvailability() != ScriptAvailability.Ready
                ? ScriptAvailability.MissingConstraintParent
                : parent.FindConstraint(Object.Name).Found
                    ? ScriptAvailability.Ready
                    : ScriptAvailability.ConstraintNotFound;
        }

        // 以定義為指令碼的那一族必須整個接走，不能只在「拿得到定義」時接：
        // 檢視同時是模組也有欄位，漏掉就會掉進資料表那一支。
        if (Object.Kind.ScriptsFromDefinition())
        {
            return string.IsNullOrWhiteSpace(Definition)
                ? ScriptAvailability.MissingDefinition
                : ScriptAvailability.Ready;
        }

        if (Columns.Count == 0)
        {
            return ScriptAvailability.MissingColumns;
        }

        // 欄位齊了也不夠：這一族的指令碼是從第四層重建的，少了索引與條件約束
        // 的 CREATE TABLE 一樣貼得上去，建出來的卻是另一張表。
        if (IsStructurePending)
        {
            return ScriptAvailability.StructurePending;
        }

        if (IsStructureUnavailable)
        {
            return ScriptAvailability.IncompleteStructure;
        }

        return MaskedExpressions().Count > 0
            ? ScriptAvailability.MissingExpressions
            : ScriptAvailability.Ready;
    }

    /// <summary>
    /// 名稱查得到、運算式卻是 NULL 的那幾項，一項一行，寫成它在 <c>CREATE TABLE</c> 裡的樣子。
    /// </summary>
    /// <remarks>
    /// 判斷與列給使用者看的是同一份：分成兩份的症狀是說「取不到」卻列不出是哪一項。
    /// 寫法只用 T-SQL 關鍵字，不必翻譯，也讓人直接對得上自己的建表指令碼。
    /// </remarks>
    private IReadOnlyList<string> MaskedExpressions()
    {
        const string Masked = "(…)";
        var lines = new List<string>();

        foreach (var column in Columns)
        {
            if (column.IsComputed && string.IsNullOrWhiteSpace(column.ComputedDefinition))
            {
                lines.Add($"{SqlIdentifier.Quote(column.Name)} AS {Masked}");
            }

            if (!string.IsNullOrEmpty(column.Script.DefaultConstraintName) && string.IsNullOrWhiteSpace(column.DefaultDefinition))
            {
                lines.Add($"{SqlIdentifier.Quote(column.Name)} DEFAULT {Masked}");
            }
        }

        foreach (var check in CheckConstraints)
        {
            if (string.IsNullOrWhiteSpace(check.Definition))
            {
                lines.Add($"CONSTRAINT {SqlIdentifier.Quote(check.Name)} CHECK {Masked}");
            }
        }

        return lines;
    }

    /// <summary>指令碼寫不寫得出來，以及寫不出來時缺的是什麼。</summary>
    private enum ScriptAvailability
    {
        Ready,
        UnscriptableKind,
        MissingDefinition,
        MissingColumns,
        MissingConstraintParent,
        ConstraintNotFound,
        IncompleteStructure,
        MissingExpressions,
        StructurePending
    }

    /// <summary>
    /// 資料不齊時的輸出：說明缺了什麼、為什麼，並把查得到的欄位與參數以註解列出來。
    /// </summary>
    /// <remarks>
    /// 整段都是註解，因為這裡沒有一行是可以執行的。猜一個 CREATE VIEW 的骨架
    /// 出來反而更糟——那是本擴充沒有讀到的東西，與 <c>SELECT *</c> 不做部分展開
    /// 是同一條理由。
    ///
    /// 原因一定要寫進輸出裡。只說「這個物件沒有指令碼」的話，使用者查不出該去看
    /// 權限、看物件還在不在，還是看連線；而查得到的欄位與參數也一起列出來，
    /// 那是這一輪唯一真的問到的東西。
    ///
    /// 缺定義與缺欄位共用這一份格式，新的一種缺法也照這裡加：兩份格式的症狀是
    /// 其中一份改了另一份沒改，而使用者看到的是兩種說法。
    /// </remarks>
    private string BuildUnavailableScript(string missing, string reason, IReadOnlyList<string>? unavailableItems = null)
    {
        // 原因是一整段，換行處各自成為一行註解：各語言在自己的句子裡斷行。
        var builder = new StringBuilder();
        SqlScriptComment.AppendLine(builder, StructureText.UnavailableHeading(Object.QualifiedName, missing), Environment.NewLine);
        SqlScriptComment.AppendLine(builder, reason, Environment.NewLine);

        // 缺的那幾項排在查得到的部分前面：原因底下緊接著就是要處理的對象。
        if (unavailableItems is { Count: > 0 })
        {
            AppendSection(builder, StructureText.UnavailableItems(unavailableItems.Count), unavailableItems);
        }

        if (Columns.Count > 0)
        {
            AppendSection(builder, StructureText.AvailableColumns(Object.Kind.ToDisplayName(), Columns.Count),
                Columns.Select(column => column.ToScriptLine()));
        }

        if (Parameters.Count > 0)
        {
            AppendSection(builder, StructureText.AvailableParameters(Parameters.Count),
                Parameters.Select(parameter => parameter.ToScriptLine()));
        }

        return builder.ToString();
    }

    private static void AppendSection(StringBuilder builder, string heading, IEnumerable<string> lines)
    {
        builder.AppendLine();
        SqlScriptComment.AppendLine(builder, heading, Environment.NewLine);

        foreach (var line in lines)
        {
            SqlScriptComment.AppendLine(builder, "    " + line, Environment.NewLine);
        }
    }
}
