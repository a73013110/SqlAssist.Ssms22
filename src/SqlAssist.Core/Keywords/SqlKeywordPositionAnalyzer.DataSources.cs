using System;
using System.Collections.Generic;
using SqlAssist.Core.Parsing;

namespace SqlAssist.Core.Keywords;

// 資料來源、選取清單與 DML 目標：哪個字開啟它們、一項寫完了沒有、還缺不缺別名。
public sealed partial class SqlKeywordPositionAnalyzer
{
    /// <summary>括號直接接在這些字後面時，括號裡的查詢是一個資料來源。</summary>
    /// <remarks>
    /// <c>IN (SELECT …)</c>、<c>EXISTS (SELECT …)</c>、<c>= (SELECT …)</c> 的括號
    /// 裡面雖然也是查詢，但那是運算式，後面接的不是別名。
    ///
    /// <c>INTO</c> 不在這裡：<c>SELECT … INTO #t</c> 的目標不是衍生資料表。
    /// <c>USING</c> 在——MERGE 的來源與 FROM 的來源是同一條文法。
    /// </remarks>
    private static readonly HashSet<string> TableSourceKeywords =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "FROM", "JOIN", "APPLY", "USING"
        };

    /// <summary><paramref name="index"/> 是開資料來源的字（<see cref="TableSourceKeywords"/>）：沒加引號的 FROM、JOIN、APPLY、USING。</summary>
    internal bool OpensTableSource(int index) => IsBareKeyword(index) && TableSourceKeywords.Contains(tokens[index].Value);

    /// <summary>緊接在左括號前面的 <paramref name="name"/> 與括號同一個單位：函式名稱，或也是函式的 UPDATE。</summary>
    private bool IsFunctionName(int name) =>
        tokens[name].Kind == SqlTokenKind.Identifier && (!IsVerbCandidate(name) || tokens[name].IsKeyword("UPDATE"));

    /// <summary>
    /// <paramref name="keyword"/> 的 FROM 或 INTO 後面接資料來源，由它所屬的動詞（<see cref="FindVerb"/>）決定：
    /// FROM 要 SELECT、UPDATE 或 DELETE，INTO 只有 FETCH 的不接。
    /// </summary>
    /// <remarks>
    /// 同一個字在別的動詞底下接的是別的東西：<c>FETCH NEXT FROM</c> 的游標、
    /// <c>RESTORE DATABASE d FROM DISK</c> 的備份裝置、<c>REVOKE … FROM</c> 的主體、
    /// <c>BULK INSERT t FROM</c> 的檔案、<c>CREATE LOGIN l FROM WINDOWS</c>。當成資料來源的症狀是
    /// <c>DISK</c> 被收成一張表，每次按鍵多查一次不存在的名稱，而 FROM 之後的清單全是資料表。
    ///
    /// INTO 反過來只有一個例外：SELECT … INTO、INSERT、MERGE 與 OUTPUT … INTO 接的都是資料表，
    /// <c>FETCH NEXT FROM c INTO</c> 接的是變數清單。當成資料來源的症狀是那裡整份列成資料表，
    /// 打 <c>@</c> 之後資料表變數也照資料來源提交。
    ///
    /// UPDATE 的 FROM 所屬的動詞是 SET：帶資料行指派的 SET（<see cref="IntroducesOptions"/>）算 UPDATE。
    /// 寫在簽章有 FROM 的函式括號裡的不是：<c>TRIM(' ' FROM x)</c>、<c>{fn EXTRACT(HOUR FROM d)}</c> 的 FROM 是函式引數的文法，之後是運算式。
    /// 只看沒關上的括號不夠——寫到一半的 <c>SELECT COUNT(u.| FROM t u</c> 括號也沒關上。其餘判不出動詞的照舊當成資料來源。
    ///
    /// 位置分析（FROM、INTO 之後，以它們為錨點的清單與子句尾端）、上下文分析的目標與範圍分析的資料來源
    /// 都問這一條。
    /// </remarks>
    internal bool IntroducesDataSource(int keyword)
    {
        if (ComparesDistinct(keyword))
        {
            return false;
        }

        var verb = FindVerb(keyword - 1);

        if (verb < 0)
        {
            var open = FindUnclosedParenthesis(keyword - 1);

            return !(tokens[keyword].IsKeyword("FROM") &&
                open >= 1 &&
                TryGetFunctionSignature(open - 1, out var signature) &&
                signature.Contains(" FROM"));
        }

        var token = tokens[verb];

        if (tokens[keyword].IsKeyword("INTO"))
        {
            return !token.IsKeyword("FETCH");
        }

        return token.IsKeyword("SELECT") ||
            token.IsKeyword("UPDATE") ||
            token.IsKeyword("DELETE") ||
            (token.IsKeyword("SET") && !IntroducesOptions(verb));
    }

    /// <summary>查出 <paramref name="name"/> 這個函式的簽章：ODBC <c>{fn</c> 跳脫裡的查 ODBC 那一份，其餘查內建函式。</summary>
    private bool TryGetFunctionSignature(int name, out string signature) =>
        name >= 2 && tokens[name - 1].IsKeyword("fn") && tokens[name - 2] is { Kind: SqlTokenKind.Operator, Value: "{" }
            ? SqlArgumentCatalog.TryGetOdbcSignature(tokens[name].Value, out signature)
            : SqlFunctionCatalog.TryGetSignature(tokens[name].Value, out signature);

    /// <summary><paramref name="index"/> 是比較運算子 <c>IS [NOT] DISTINCT FROM</c> 的 FROM，不是子句。</summary>
    /// <remarks>
    /// 當成子句的話之後列的是資料表，運算元寫完（<c>WHEN a IS DISTINCT FROM NULL </c>）又成了資料來源的尾端，列不出 THEN。
    /// </remarks>
    private bool ComparesDistinct(int index)
    {
        return index >= 2 &&
            tokens[index].IsKeyword("FROM") &&
            tokens[index - 1].IsKeyword("DISTINCT") &&
            (tokens[index - 2].IsKeyword("IS") || (index >= 3 && tokens[index - 2].IsKeyword("NOT") && tokens[index - 3].IsKeyword("IS")));
    }

    /// <summary>
    /// <paramref name="index"/> 這個詞元之後是游標名稱：<c>OPEN</c>、<c>CLOSE</c>、<c>DEALLOCATE</c>、
    /// 游標語句的 <c>FETCH</c>、<c>FETCH … FROM</c>、<c>WHERE CURRENT OF</c>，以及接在它們後面的 <c>GLOBAL</c>。
    /// </summary>
    /// <remarks>
    /// <c>GLOBAL</c> 不是關鍵字，當成名稱的話 <c>FETCH NEXT FROM GLOBAL </c> 就是游標已經寫完、只剩 <c>INTO</c>。
    /// 它後面再一個 <c>GLOBAL</c> 才是名稱。<c>OFFSET 0 ROWS FETCH</c> 的 FETCH 不是一句的開頭，不算。
    ///
    /// 位置分析（<c>FETCH NEXT FROM c </c> 的尾端）與上下文分析的目標都問這一條。
    /// </remarks>
    internal bool IntroducesCursor(int index)
    {
        // 不看關鍵字目錄：GLOBAL 不在裡面。加引號的由 IsKeyword 擋掉，點號後面的是名稱的一段。
        if (index < 0 || (index >= 1 && tokens[index - 1].IsPunctuation(".")))
        {
            return false;
        }

        var token = tokens[index];

        if (token.IsKeyword("GLOBAL"))
        {
            return index >= 1 && !tokens[index - 1].IsKeyword("GLOBAL") && IntroducesCursor(index - 1);
        }

        return token.IsKeyword("OPEN") ||
            token.IsKeyword("CLOSE") ||
            token.IsKeyword("DEALLOCATE") ||
            (token.IsKeyword("FETCH") && IsStatementHead(index)) ||
            (token.IsKeyword("OF") && index >= 1 && tokens[index - 1].IsKeyword("CURRENT")) ||
            (token.IsKeyword("FROM") && FindVerb(index - 1) is var verb and >= 0 && tokens[verb].IsKeyword("FETCH"));
    }

    /// <summary>
    /// 選取清單或資料來源清單的最後一項剛寫完，而且還沒有別名。
    /// </summary>
    /// <remarks>
    /// 一條規則涵蓋兩種清單：<b>最後一個運算元前面不緊鄰另一個運算元</b>。
    /// <c>SELECT a b </c>、<c>FROM t a </c> 的 <c>b</c>、<c>a</c> 前面緊鄰一個運算元，
    /// 那就是別名，已經寫完了；<c>AS</c> 同理。
    ///
    /// 運算元的結尾是識別字（含多段名稱）、變數、右括號、字串與數值常值、
    /// <c>CASE … END</c> 的 <c>END</c>，以及 <c>NULL</c> 這種自成一項的關鍵字；
    /// <c>*</c> 不算——<c>SELECT * </c> 與 <c>SELECT t.* </c> 後面不能接別名。
    ///
    /// 兩種清單的差別只在「一項」長什麼樣：資料來源是一個名稱或一次資料表值函式
    /// 呼叫，前面必須直接是 FROM／JOIN／APPLY／USING 或 FROM 清單的逗號；選取清單
    /// 的一項是一整個運算式（<c>a + b</c>、<c>COUNT(*)</c>），往回走到 SELECT、
    /// 逗號或 TOP 子句才算數，途中穿過沒關上的括號或 CASE 就不是清單這一層。
    /// </remarks>
    private bool IsUnaliasedItem(
        int last,
        SqlKeywordPosition keywords)
    {
        // 運算元之後的 AT、函式呼叫之後的 OVER 是疊在子句尾端上的，不改變這一項接不接別名。
        keywords &= ~(SqlKeywordPosition.OperandTail | SqlKeywordPosition.FunctionCallTail);
        var dataSource = keywords == SqlKeywordPosition.TableSourceTail;

        if (!dataSource && keywords != SqlKeywordPosition.SelectListTail)
        {
            return false;
        }

        var start = FindOperandStart(last, dataSource);

        if (start < 1)
        {
            return false;
        }

        return dataSource
            ? OpensDataSource(start - 1)
            : OpensSelectItem(start - 1);
    }

    /// <summary>
    /// <paramref name="last"/> 是一個運算元的結尾時，回傳那個運算元的第一個詞元；否則 -1。
    /// </summary>
    /// <param name="dataSource">
    /// 資料來源那一層：只收名稱、變數與資料表值函式呼叫。常值不是資料來源，
    /// 而前面不是函式名稱的括號是資料表提示（<c>WITH (NOLOCK)</c>）或括號包起來的
    /// 聯結，兩者後面都不接別名。
    ///
    /// 資料來源的後綴屬於同一個運算元，別名寫在整個後綴之後：
    /// <c>FOR PATH</c>、<c>FOR SYSTEM_TIME …</c>（見 <see cref="FindTableNameSuffix"/>），以及資料表值函式
    /// 呼叫後面緊接的 <c>WITH (…)</c> 資料行結構描述（<c>OPENJSON(@j) WITH (a int)</c>）。
    /// 名稱後面的 <c>WITH (…)</c> 是資料表提示，不是這一種。
    /// </param>
    private int FindOperandStart(int last, bool dataSource)
    {
        if (dataSource && FindTableNameSuffix(last) is var suffix and >= 1)
        {
            last = suffix - 1;
        }

        var token = tokens[last];

        if (token.IsPunctuation(")"))
        {
            var open = SqlTokenNavigator.FindOpeningParenthesis(tokens, last);

            while (dataSource &&
                   open >= 2 &&
                   tokens[open - 1].IsKeyword("WITH") &&
                   tokens[open - 2].IsPunctuation(")"))
            {
                open = SqlTokenNavigator.FindOpeningParenthesis(tokens, open - 2);
            }

            if (open < 0)
            {
                return -1;
            }

            // 資料來源那一層連關鍵字也當成名稱收進來：OPENJSON、OPENROWSET 是關鍵字，
            // 而 WITH、FROM 收進來之後前面接的不是資料來源的開頭，下一步自己會擋掉。
            var name = open - 1;

            if (name >= 0 &&
                tokens[name].Kind == SqlTokenKind.Identifier &&
                (dataSource || !IsBareKeyword(name)))
            {
                return SqlTokenNavigator.SkipQualifiedNameBackward(tokens, name);
            }

            return dataSource ? -1 : open;
        }

        switch (token.Kind)
        {
            case SqlTokenKind.Variable:
                return last;
            case SqlTokenKind.Number:
            case SqlTokenKind.String:
                return dataSource ? -1 : last;
            case SqlTokenKind.Identifier when !IsBareKeyword(last):
                return SqlTokenNavigator.SkipQualifiedNameBackward(tokens, last);
            case SqlTokenKind.Identifier when !dataSource && token.IsKeyword("END"):
                return FindCaseStart(last);
            case SqlTokenKind.Identifier when !dataSource && SqlKeywordCatalog.EndsItem(token.Value):
                return last;
            default:
                return -1;
        }
    }

    /// <summary><paramref name="previous"/> 之後開始的是資料來源清單裡接得了別名的一項。</summary>
    /// <remarks>
    /// MERGE 的目標（<c>MERGE INTO t </c>、<c>MERGE t </c>）也算：它與 USING 的來源
    /// 一樣接得了別名，而 MERGE 與 USING 都是 <see cref="ClauseAnchors"/> 的錨點。
    ///
    /// 不接資料來源的 FROM（<see cref="IntroducesDataSource"/>）與 DELETE 自己的 FROM 不算，
    /// 見 <see cref="NamesDeleteTarget"/>。
    /// </remarks>
    private bool OpensDataSource(int previous)
    {
        var token = tokens[previous];

        if (token.Kind == SqlTokenKind.Identifier &&
            !token.IsQuoted &&
            (TableSourceKeywords.Contains(token.Value) ||
             token.IsKeyword("MERGE") ||
             (token.IsKeyword("INTO") && previous >= 1 && tokens[previous - 1].IsKeyword("MERGE"))))
        {
            return !token.IsKeyword("FROM") || (IntroducesDataSource(previous) && !NamesDeleteTarget(previous));
        }

        // FROM a, b | 的逗號也開啟一個資料來源，但 SELECT a, b | 的不是。
        return token.IsPunctuation(",")
            && FindAnchorPosition(previous - 1, ListAnchors) == SqlKeywordPosition.DataSource;
    }

    /// <summary><paramref name="from"/> 的 FROM 帶出的是 DELETE 自己的目標。</summary>
    /// <remarks>
    /// <c>DELETE [TOP (5)] FROM t</c> 的 FROM 後面是動詞的目標，文法不接別名；
    /// <c>DELETE a FROM t a JOIN …</c> 的第二個 FROM 才是一般的資料來源。
    /// DELETE 的 FROM 前面還沒寫目標名稱時就是目標。
    /// </remarks>
    private bool NamesDeleteTarget(int from)
    {
        var verb = FindVerb(from - 1);

        if (verb < 0 || !tokens[verb].IsKeyword("DELETE"))
        {
            return false;
        }

        for (var index = from - 1; index > verb; index--)
        {
            if (tokens[index].IsPunctuation(")"))
            {
                index = SqlTokenNavigator.FindOpeningParenthesis(tokens, index);
                continue;
            }

            if (tokens[index].Kind == SqlTokenKind.Identifier && !IsBareKeyword(index))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 最後一個運算元前面是 <paramref name="previous"/>，而它屬於選取清單這一層的
    /// 同一項，而且那一項還沒有別名。
    /// </summary>
    private bool OpensSelectItem(int previous)
    {
        // 緊鄰另一個運算元或 AS：別名已經寫了。TOP 的引數例外，它不是清單的一項。
        if (tokens[previous].IsKeyword("AS") ||
            (FindOperandStart(previous, dataSource: false) >= 0 &&
             !EndsTopClause(previous)))
        {
            return false;
        }

        for (var index = previous; index >= 0; index--)
        {
            var token = tokens[index];

            if (EndsTopClause(index) ||
                token.IsKeyword("SELECT") ||
                token.IsPunctuation(","))
            {
                return true;
            }

            if (token.IsPunctuation(")"))
            {
                index = SqlTokenNavigator.FindOpeningParenthesis(tokens, index);

                if (index < 0)
                {
                    return false;
                }

                continue;
            }

            if (token.IsKeyword("END"))
            {
                index = FindCaseStart(index);

                if (index < 0)
                {
                    return false;
                }

                continue;
            }

            // 沒關上的括號是函式引數或子查詢的裡面；CASE 的各段是 CASE 的裡面。
            // 兩者都不是清單這一層，後面接的不會是別名。
            if (token.IsPunctuation("(") ||
                token.IsKeyword("CASE") ||
                token.IsKeyword("WHEN") ||
                token.IsKeyword("THEN") ||
                token.IsKeyword("ELSE"))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// <paramref name="last"/> 是 <c>SELECT [DISTINCT|ALL] TOP …</c> 子句的最後一個詞元。
    /// </summary>
    /// <remarks>
    /// <c>TOP 10</c>、<c>TOP (10)</c>、<c>TOP @n</c>，後面可以再接 <c>PERCENT</c> 與
    /// <c>WITH TIES</c>。TOP 的引數不是選取清單的第一項：當成一項的話，
    /// <c>SELECT TOP 10 </c> 會判成清單尾端，列出 FROM 而不是欄位與 CASE。
    /// </remarks>
    private bool EndsTopClause(int last) =>
        FindTopClauseOwner(last) is var owner and >= 0 && tokens[owner].IsKeyword("SELECT");

    /// <summary>
    /// <paramref name="last"/> 結束一個 TOP 子句時回傳寫它的那個動詞（SELECT、INSERT、UPDATE、DELETE、MERGE）；否則 -1。
    /// </summary>
    /// <remarks>
    /// DML 的 TOP 只寫得出 <c>TOP (n) [PERCENT]</c>，沒有 WITH TIES。寫完之後回到動詞之後那一格：
    /// <c>MERGE TOP (10) </c> 接的是 INTO 與目標，右括號不是衍生資料表。
    /// </remarks>
    private int FindTopClauseOwner(int last)
    {
        var index = last;
        var ties = tokens[index].IsKeyword("TIES");

        if (ties)
        {
            if (index < 1 || !tokens[index - 1].IsKeyword("WITH"))
            {
                return -1;
            }

            index -= 2;
        }

        if (index >= 0 && tokens[index].IsKeyword("PERCENT"))
        {
            index--;
        }

        if (index < 0)
        {
            return -1;
        }

        int top;

        if (tokens[index].IsPunctuation(")"))
        {
            top = SqlTokenNavigator.FindOpeningParenthesis(tokens, index) - 1;
        }
        else if (tokens[index].Kind is SqlTokenKind.Number or SqlTokenKind.Variable)
        {
            top = index - 1;
        }
        else
        {
            return -1;
        }

        if (top < 1 || !tokens[top].IsKeyword("TOP"))
        {
            return -1;
        }

        var before = top - 1;

        if (tokens[before].IsKeyword("DISTINCT") || tokens[before].IsKeyword("ALL"))
        {
            before--;
        }

        if (before >= 0 && tokens[before].IsKeyword("SELECT"))
        {
            return before;
        }

        return !ties && before == top - 1 && tokens[index].IsPunctuation(")") && IsDmlVerb(before) ? before : -1;
    }

    /// <summary>
    /// <paramref name="index"/> 是 AFTER、BEFORE 之後的 INSERT、UPDATE、DELETE：安全性原則 BLOCK 述詞的作業
    /// （<c>ON t AFTER UPDATE</c>），不是 DML 的動詞。
    /// </summary>
    /// <remarks>
    /// 當成動詞的話 <c>AFTER UPDATE</c> 之後是資料來源、<c>WITH (…)</c> 之後借到它的尾端，換行寫的下一句也認不出開頭。
    /// 觸發程序的事件由事件清單先認走（<see cref="FindStatementSlot"/>）。
    /// </remarks>
    internal bool NamesBlockOperation(int index) =>
        index >= 1 && IsDmlEvent(index) && (tokens[index - 1].IsKeyword("AFTER") || tokens[index - 1].IsKeyword("BEFORE"));

    private bool IsDmlVerb(int index) =>
        tokens[index].IsKeyword("INSERT") || tokens[index].IsKeyword("UPDATE") ||
        tokens[index].IsKeyword("DELETE") || tokens[index].IsKeyword("MERGE");

    /// <summary>
    /// <paramref name="last"/> 之後是 DML 動詞的目標時回傳那個動詞；否則 -1。
    /// </summary>
    /// <remarks>
    /// 目標緊接在開始一句的動詞或它的 <c>TOP (n) [PERCENT]</c> 之後：<c>UPDATE </c>、<c>DELETE </c>、
    /// <c>INSERT </c>、<c>MERGE TOP (10) </c>。DELETE 的 FROM 與 INSERT、MERGE 的 INTO 可以省略，
    /// 省略之後那一格與 <c>DELETE FROM </c>、<c>INSERT INTO </c> 是同一個目標；只認寫了那個字的症狀是
    /// <c>DELETE #t</c> 列不出指令碼的暫存資料表。寫了的由 <see cref="IntroducesDataSource"/> 答。
    ///
    /// 動詞要開始一句 DML：一句的開頭，或可組合 DML 括號的第一個字（<c>FROM (MERGE dbo.Loan AS t …</c>，判準與
    /// <see cref="SqlTokenNavigator.OpensQuery"/> 相同）。只認一句開頭的症狀是括號裡的 MERGE 收不到目標，
    /// <c>THEN UPDATE SET </c> 只列來源的別名。
    /// 不開始一句的同一個字不是動詞：<c>THEN UPDATE</c> 接 SET，權限清單的 INSERT、DELETE 接逗號或 ON，
    /// 安全性原則的 <c>AFTER UPDATE</c> 是作業（<see cref="IsStatementHead"/> 已排除）。
    /// </remarks>
    internal int FindDmlTarget(int last)
    {
        var verb = FindTopClauseOwner(last) is var owner and >= 0 ? owner : last;

        return IsDmlVerb(verb) && (IsStatementHead(verb) || OpensComposableDml(verb)) ? verb : -1;
    }

    /// <summary><paramref name="verb"/> 是可組合 DML 括號（<c>FROM (</c>）的第一個字。</summary>
    private bool OpensComposableDml(int verb) =>
        verb >= 1 && tokens[verb - 1].IsPunctuation("(") && SqlTokenNavigator.OpensQuery(tokens, verb - 1);

    /// <summary>
    /// <paramref name="last"/> 結束資料表名稱的 <c>FOR</c> 後綴時回傳那個 FOR；否則 -1。
    /// </summary>
    /// <remarks>
    /// 兩種後綴都寫在名稱與別名之間：圖形查詢的 <c>FOR PATH</c>，與時態表的 <c>FOR SYSTEM_TIME</c>。
    /// 後者五種寫法：<c>ALL</c>、<c>AS OF v</c>、<c>FROM v TO v</c>、<c>BETWEEN v AND v</c>、
    /// <c>CONTAINED IN (v, v)</c>，v 是常值或變數。只認寫完的：<c>AS OF </c> 還在等值，
    /// 那時的位置與名字都照一般規則判——<c>FOR SYSTEM_TIME AS </c> 不能被當成別名。
    /// </remarks>
    private int FindTableNameSuffix(int last)
    {
        var index = last;

        if (index >= 1 && tokens[index].IsKeyword("PATH") && tokens[index - 1].IsKeyword("FOR"))
        {
            return index - 1;
        }

        if (tokens[index].IsPunctuation(")"))
        {
            index = SqlTokenNavigator.FindOpeningParenthesis(tokens, index);

            if (index < 2 || !tokens[index - 1].IsKeyword("IN") || !tokens[index - 2].IsKeyword("CONTAINED"))
            {
                return -1;
            }

            index -= 3;
        }
        else if (tokens[index].IsKeyword("ALL"))
        {
            index--;
        }
        else if (IsTemporalValue(tokens[index]) && index >= 2)
        {
            var keyword = tokens[index - 1];

            if (keyword.IsKeyword("OF") && tokens[index - 2].IsKeyword("AS"))
            {
                index -= 3;
            }
            else if (index >= 4 &&
                     IsTemporalValue(tokens[index - 2]) &&
                     ((keyword.IsKeyword("TO") && tokens[index - 3].IsKeyword("FROM")) ||
                      (keyword.IsKeyword("AND") && tokens[index - 3].IsKeyword("BETWEEN"))))
            {
                index -= 4;
            }
            else
            {
                return -1;
            }
        }
        else
        {
            return -1;
        }

        return index >= 1 && tokens[index].IsKeyword("SYSTEM_TIME") && tokens[index - 1].IsKeyword("FOR")
            ? index - 1
            : -1;
    }

    private static bool IsTemporalValue(SqlToken token) =>
        token.Kind is SqlTokenKind.String or SqlTokenKind.Variable or SqlTokenKind.Number;

    /// <summary>
    /// <paramref name="index"/> 是 DML 的 <c>OUTPUT</c> 子句：所屬的動詞是 INSERT、UPDATE（含它的 SET）、
    /// DELETE 或 MERGE。
    /// </summary>
    /// <remarks>
    /// 同一個字也是參數的修飾（<c>@Count int OUTPUT</c>、<c>EXEC p @x = @y OUTPUT</c>），那裡的動詞是
    /// CREATE、ALTER、EXEC，後面不是選取清單。
    ///
    /// OUTPUT 的清單是一份選取清單：開頭與逗號之後是運算式，一項寫完接 <c>AS</c>、<c>INTO</c>，以及那句 DML
    /// 在 OUTPUT 之前就接得了的字（UPDATE 的 FROM、WHERE，INSERT 的 VALUES）。只認子句錨點的話，
    /// UPDATE 的 OUTPUT 清單借到 SET：一項寫完沒有 AS、INTO，逗號之後還當成指派、只列目標的資料行。
    /// </remarks>
    private bool IsDmlOutput(int index)
    {
        if (!tokens[index].IsKeyword("OUTPUT") || !IsBareKeyword(index) || FindVerb(index - 1) is not (var verb and >= 0))
        {
            return false;
        }

        var token = tokens[verb];

        return token.IsKeyword("INSERT") ||
            token.IsKeyword("UPDATE") ||
            token.IsKeyword("DELETE") ||
            token.IsKeyword("MERGE") ||
            (token.IsKeyword("SET") && !IntroducesOptions(verb));
    }

    /// <summary>
    /// <paramref name="index"/> 是 Service Broker 的 <c>RECEIVE</c>：一句的開頭或 <c>WAITFOR (</c> 之後。
    /// </summary>
    /// <remarks>
    /// 它的資料行清單與 DML 的 OUTPUT 一樣是一份選取清單。RECEIVE 不是保留字，不認的話逗號之後走到語句開頭、
    /// 判不出位置，每一個附加片語的字（GET、MOVE）都進場。
    /// </remarks>
    private bool OpensReceiveList(int index)
    {
        return tokens[index].IsKeyword("RECEIVE") &&
            (IsStatementHead(index) || index >= 2 && tokens[index - 1].IsPunctuation("(") && tokens[index - 2].IsKeyword("WAITFOR"));
    }

    /// <summary>
    /// 往回、同一層裡 <paramref name="from"/> 所屬的 DML <c>OUTPUT</c>；遇到動詞或 OUTPUT 之後的子句之前沒有就是 -1。
    /// </summary>
    /// <remarks>
    /// OUTPUT 子句寫完之後接的子句（UPDATE、DELETE 的 FROM、WHERE、OPTION，INSERT 的 VALUES、DEFAULT VALUES）
    /// 不屬於它：<c>UPDATE … OUTPUT … FROM </c> 之後的 inserted 不是 OUTPUT 那一份。
    /// </remarks>
    internal int FindDmlOutput(int from)
    {
        for (var index = from; index >= 0; index--)
        {
            var token = tokens[index];

            if (token.IsPunctuation(")"))
            {
                index = SqlTokenNavigator.FindOpeningParenthesis(tokens, index);

                if (index < 0)
                {
                    return -1;
                }

                continue;
            }

            // 沒關上的函式括號還在清單裡（OUTPUT COMPRESS(deleted.|），開啟查詢的才是別的範圍。
            if (token.IsPunctuation(";") ||
                (token.IsPunctuation("(") && SqlTokenNavigator.OpensQuery(tokens, index)) ||
                IsVerbCandidate(index) ||
                EndsOutputClause(index))
            {
                return -1;
            }

            if (IsDmlOutput(index))
            {
                return index;
            }
        }

        return -1;
    }

    private bool EndsOutputClause(int index) =>
        IsBareKeyword(index) &&
        (tokens[index].IsKeyword("FROM") ||
            tokens[index].IsKeyword("WHERE") ||
            tokens[index].IsKeyword("OPTION") ||
            tokens[index].IsKeyword("VALUES") ||
            tokens[index].IsKeyword("DEFAULT"));
}
