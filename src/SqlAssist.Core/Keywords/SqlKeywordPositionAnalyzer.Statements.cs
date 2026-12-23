using SqlAssist.Core.Parsing;

namespace SqlAssist.Core.Keywords;

// 語句與區塊的界線：這一句從哪裡開始、到哪裡寫完、動詞是哪一個。
public sealed partial class SqlKeywordPositionAnalyzer
{
    /// <summary>這些位置又換了行時，這裡同時也可能是下一個敘述的開頭。</summary>
    /// <remarks>
    /// 子句尾端之外還有 SET 選項名稱之後：識別字的選項值（<c>SET DATEFORMAT dmy</c>）
    /// 在詞元上與名稱分不開，見 <see cref="FindSetOptionPart"/>；以及資料行定義的尾端，
    /// <c>ALTER TABLE t ADD a int</c> 寫在括號外，一句就寫完了（括號裡的由 <see cref="AddStatementStartOnNewLine"/> 排除）。
    /// 序列的選項也是：選項不以逗號分隔、全都可以不寫，<c>CREATE SEQUENCE s CACHE⏎CREATE</c> 的第二個 CREATE 是下一句。
    /// 外部索引鍵寫完參考或一個動作（<c>ON DELETE CASCADE</c>、<c>NOT FOR REPLICATION</c>）同理：<c>ALTER TABLE t ADD … REFERENCES u (a)</c>
    /// 寫在括號外就寫完了一句。不在這裡的位置，由片語說這一句寫完了（<see cref="PhraseEndsStatement"/>）。
    /// </remarks>
    private const SqlKeywordPosition StatementEndPositions =
        SqlKeywordPosition.SelectListTail |
        SqlKeywordPosition.TableSourceTail |
        SqlKeywordPosition.ExpressionTail |
        SqlKeywordPosition.OrderByTail |
        SqlKeywordPosition.GroupByTail |
        SqlKeywordPosition.SelectIntoTail |
        SqlKeywordPosition.FetchTail |
        SqlKeywordPosition.UpdateSetTail |
        SqlKeywordPosition.ColumnDefinitionTail |
        SqlKeywordPosition.ReferencesTail |
        SqlKeywordPosition.SequenceOption |
        SqlKeywordPosition.SetOptionValue;

    /// <summary>
    /// 子句寫完又換了行時，把語句開頭補進位置裡。
    /// </summary>
    /// <remarks>
    /// T-SQL 的分號是選用的，所以敘述的結尾沒有任何詞元標示得出來：
    /// <c>WHERE a = 1</c> 之後換行寫 <c>SELECT</c> 與換行寫 <c>AND</c>，在詞元串流上
    /// 完全一樣。少了這一條的症狀是使用者不打分號時，下一句的所有語句級片段
    /// （<c>ssf</c>…）在清單裡一個都沒有，而打了分號就有——他看不出兩者的差別，
    /// 只會覺得片段時有時無。
    ///
    /// 補的是位元而不是換掉：位置本來就是旗標，<c>AND</c>、<c>OR</c>、<c>ORDER</c>
    /// 這些續寫子句的字一個都不能少。猜錯敘述邊界的代價必須是清單多幾個字，
    /// 不能是少幾個字。
    ///
    /// 選取清單尾端也可能結束敘述：<c>SELECT dbo.fn_Fee('')</c> 不需要 FROM。
    /// 舊版為了減少候選而排除它，導致函式、常數與變數查詢後都必須補分號才能打片段。
    /// 不依函式名稱特判，也不放行成 Any；保留尾端旗標，讓 FROM 與下一句同時可選。
    ///
    /// 換行是唯一的線索，理由與 <see cref="StaysOnSameLine"/> 相同，只是方向相反：
    /// 同一行代表他還在寫同一個子句。
    ///
    /// 這也是語句開頭的判準之一（隱含的界線），見 <see cref="IsStatementHead"/>。
    /// </remarks>
    /// <param name="position">換行之前那一格的位置。</param>
    /// <param name="last">子句最後一個詞元。</param>
    /// <param name="gapEnd">換行要落在 <paramref name="last"/> 之後、這個位置之前。</param>
    private SqlKeywordPosition AddStatementStartOnNewLine(SqlKeywordPosition position, int last, int gapEnd)
    {
        if ((position & SqlKeywordPosition.StatementStart) != SqlKeywordPosition.None ||
            last < 0 ||
            !StartsOnNewLine(tokens[last].End, gapEnd, textBeforeToken) ||
            ((position & StatementEndPositions) == SqlKeywordPosition.None && !PhraseEndsStatement(position, last)))
        {
            return position;
        }

        // 函式引數、子查詢與 CTE 還在括號內時，換行不代表可以開始獨立敘述。
        return FindUnclosedParenthesis(last) < 0
            ? position | SqlKeywordPosition.StatementStart
            : position;
    }

    /// <summary>
    /// 寫到 <paramref name="last"/> 確定比對到的子句片語說這一句已經完整（<see cref="SqlClausePhrase.EndsStatement"/>）。
    /// </summary>
    /// <remarks>
    /// 子句尾端之外，一句也在標頭寫完時結束：<c>RESTORE DATABASE d</c>（只做復原）、<c>ALTER PARTITION SCHEME ps NEXT USED</c>。
    /// 那一格的位置是選項清單或判不出來，哪些標頭寫得完由產生器以剖析器判定、記在片語上，這裡不另列。
    /// </remarks>
    /// <param name="position">位置分析對 <paramref name="last"/> 之後那一格的回報，不含換行補上的語句開頭。</param>
    private bool PhraseEndsStatement(SqlKeywordPosition position, int last)
    {
        if (!phraseEnds.TryGetValue(last, out var ends))
        {
            ends = SqlClausePhraseCatalog.EndsStatement(tokens, last + 1, position, this);
            phraseEnds[last] = ends;
        }

        return ends;
    }

    /// <summary><paramref name="previousTokenEnd"/> 到 <paramref name="gapEnd"/> 之間隔了至少一個換行。</summary>
    internal static bool StartsOnNewLine(int previousTokenEnd, int gapEnd, string textBeforeToken)
    {
        // 詞法分析已略過註解；直接查看詞元後的間隙，避免區塊註解遮住換行，
        // 也不會把字串或加引號名稱內的換行誤認成敘述邊界。
        for (var index = previousTokenEnd; index < gapEnd; index++)
        {
            var character = textBeforeToken[index];

            if (character is '\r' or '\n')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 子句寫完之後，這一句可能就此結束：換了行補上語句開頭，IF 只有一句的主體補上 ELSE。
    /// </summary>
    private SqlKeywordPosition AddStatementEnd(SqlKeywordPosition position, int last, int gapEnd)
    {
        position = AddStatementStartOnNewLine(position, last, gapEnd);

        return EndsIfBody(position, last) ? position | SqlKeywordPosition.IfBodyEnd : position;
    }

    /// <summary>
    /// 一句寫到 <paramref name="last"/> 已經完整的話，它是 IF 只有一句的主體。
    /// </summary>
    /// <remarks>
    /// 寫完一句的子句片語拿它問：<c>IF 1 = 1 COMMIT </c> 的位置判不出來，句子寫完了是片語說的，
    /// 這裡只回答寫完的這一句是不是 IF 的主體，判法與游標處的 <see cref="SqlKeywordPosition.IfBodyEnd"/> 同一條。
    /// </remarks>
    internal bool EndsIfBodyAt(int last) => EndsIfBody(SqlKeywordPosition.StatementStart, last);

    /// <summary>
    /// 游標前那一句可能已經寫完，而它是 IF 只有一句的主體：<c>IF @a = 1 SELECT 1 </c>。
    /// </summary>
    /// <remarks>
    /// 主體從 IF 的條件寫完之後的語句開頭開始，所以問的是：這一句的開頭前面那個詞元，
    /// 所在的那一句是不是以 IF 開頭。已經有主體的 IF（<c>IF a SELECT 1 SELECT 2 </c>）、
    /// ELSE 之後那一句與 WHILE 的主體都不是。
    ///
    /// 這一句還停在自己的條件裡（<c>IF a IF b = 1 </c>）時不算，ELSE、<c>BEGIN TRY</c>
    /// 這種打開下一句的邊界之後也還沒有寫完的一句。主體是 <c>BEGIN … END</c> 時由
    /// <see cref="SqlKeywordPosition.BlockEnd"/> 給 ELSE。
    ///
    /// 分號說它前面那一句寫完了，問的就是那一句：<c>IF @a = 1 PRINT 'x'; </c> 之後仍接 ELSE。
    /// 那一句自己判不出位置（<c>PRINT</c>）也一樣，分號已經替它說了；<c>BEGIN … END;</c> 的 END 之後本來就接 ELSE。
    /// </remarks>
    private bool EndsIfBody(SqlKeywordPosition position, int last)
    {
        if (last >= 1 && tokens[last].IsPunctuation(";"))
        {
            var before = KeywordsBefore(last);

            if (before != SqlKeywordPosition.Any && (before & SqlKeywordPosition.BlockEnd) != SqlKeywordPosition.None)
            {
                return true;
            }

            last--;
            position = SqlKeywordPosition.StatementStart;
        }

        if (last < 0 ||
            position == SqlKeywordPosition.Any ||
            (position & (StatementEndPositions | SqlKeywordPosition.StatementStart)) == SqlKeywordPosition.None ||
            FindBlockBoundary(last) == SqlKeywordPosition.StatementStart)
        {
            return false;
        }

        var head = FindStatementStart(last);

        if (head < 1 || head > last || tokens[head].IsKeyword("IF") || tokens[head].IsKeyword("WHILE"))
        {
            return false;
        }

        var condition = FindStatementStart(head - 1);

        return condition < head && tokens[condition].IsKeyword("IF");
    }

    /// <summary>
    /// <paramref name="from"/> 所在的那一句從哪個詞元開始。
    /// </summary>
    /// <remarks>
    /// 分號與 GO 之後、語句開頭（<see cref="IsStatementHead"/>）都是界線；
    /// <paramref name="from"/> 本身是分號或 GO 時回傳它的下一個，那一句還是空的。
    /// 括號整組跳過，沒關上的左括號照樣穿過去，理由與 <see cref="FindAnchorPosition"/> 相同。
    /// </remarks>
    private int FindStatementStart(int from)
    {
        for (var index = from; index >= 0; index--)
        {
            var token = tokens[index];

            if (token.IsPunctuation(")"))
            {
                var open = SqlTokenNavigator.FindOpeningParenthesis(tokens, index);

                if (open < 0)
                {
                    return index + 1;
                }

                index = open;
                continue;
            }

            if (token.IsPunctuation(";") || token.IsKeyword("GO"))
            {
                return index + 1;
            }

            if (IsStatementHead(index))
            {
                return index;
            }
        }

        return 0;
    }

    /// <summary>
    /// <paramref name="index"/> 是一句的開頭：能開始一句的關鍵字，而且前一格是一句的界線。
    /// </summary>
    /// <remarks>
    /// 能開始一句的字也寫在一句的中間：<c>WITH (NOLOCK)</c>、<c>DROP TABLE IF EXISTS</c>、
    /// <c>INSERT … SELECT</c>、MERGE 的 <c>THEN UPDATE</c>。分得開它們的是前一格，界線有兩種：
    ///
    /// <list type="bullet">
    /// <item><b>明確的</b>：前一格的位置含語句開頭、區塊開頭或區塊的 END——分號、GO、BEGIN、
    /// ELSE、模組標頭的 AS、IF 的條件、SET 選項的值、寫完一整句的字（<c>BREAK</c>）之後。</item>
    /// <item><b>隱含的</b>：T-SQL 的分號是選用的。子句寫完又換了行
    /// （<see cref="AddStatementStartOnNewLine"/>）或接著保留字（<see cref="FollowsFinishedClause"/>），
    /// 或前一句沒有子句關鍵字、判不出位置，而它寫到一個運算元或寫完一整句的字（<see cref="MayEndStatement"/>）。</item>
    /// </list>
    ///
    /// 隱含的界線只是猜測，剖析器不看換行：前一句寫到這裡比對到的子句片語接得上這個字時，
    /// 它是前一句的下一段（<see cref="SqlClausePhraseCatalog.Continues"/>）。<c>OFFSET 0 ROWS⏎FETCH</c>
    /// 的 FETCH 接的是 NEXT 5 ROWS ONLY，<c>ALTER DATABASE d⏎SET</c> 的 SET 是資料庫選項；
    /// 當成開頭的話，語句說明開出資料指標的 FETCH，範圍分析把後半句切成下一句。
    ///
    /// 前一格判不出位置、前一個詞元又還沒寫完（<c>DROP TABLE |IF</c>、<c>THEN |UPDATE</c>、
    /// <c>FOR |SELECT</c>）時不是開頭：那裡的字屬於同一句。
    ///
    /// <c>WITH</c> 只認明確的界線：CTE 前一句必須以分號結束（SQL Server 錯誤 319），
    /// 而同一個字在 <c>CREATE VIEW v⏎WITH SCHEMABINDING</c>、<c>EXEC p WITH RECOMPILE</c>
    /// 裡接在隱含的界線後面，卻是那一句的選項。
    ///
    /// <c>SET</c> 接在隱含的界線後面時還要問它所屬的動詞：<c>UPDATE t⏎SET</c> 是 UPDATE 的子句
    /// （<see cref="IntroducesOptions"/>）。當成一句的開頭的話，範圍分析把 UPDATE 的目標切掉，
    /// IF 只有一句的主體也找錯開頭。
    ///
    /// 不是關鍵字的語句開頭（<c>COPY</c>、<c>ENABLE</c>，見 <see cref="SqlKeywordCatalog.StartsStatementAsPhrase"/>）
    /// 照同一條判準；否則 <c>)⏎COPY</c> 的 COPY 被當成名稱，那一句的片語一個都比對不到。
    /// </remarks>
    internal bool IsStatementHead(int index)
    {
        var token = tokens[index];

        if (token.Kind != SqlTokenKind.Identifier || !StartsStatementHere(index) || NamesBlockOperation(index))
        {
            return false;
        }

        if (index == 0)
        {
            return true;
        }

        if (heads.TryGetValue(index, out var known))
        {
            return known;
        }

        var before = KeywordsBefore(index);
        bool head;

        if (before != SqlKeywordPosition.Any && (before & StatementBoundaries) != SqlKeywordPosition.None)
        {
            head = true;
        }
        else if (token.IsKeyword("WITH"))
        {
            head = false;
        }
        else
        {
            head = before == SqlKeywordPosition.Any
                ? MayEndStatement(index - 1)
                : (AddStatementStartOnNewLine(before, index - 1, token.Start) & SqlKeywordPosition.StatementStart)
                    != SqlKeywordPosition.None || FollowsFinishedClause(before, index);

            // 隱含的界線是猜的，剖析器不猜：前一句寫到這裡接得上這個字，它就還是那一句。
            head = head && !SuppliesInsertRows(index) &&
                !SqlClausePhraseCatalog.Continues(tokens, index, before, this, token.Value);
        }

        if (head && token.IsKeyword("SET") && !IntroducesOptions(index))
        {
            head = false;
        }

        heads[index] = head;
        return head;
    }

    /// <summary><paramref name="colon"/> 是 GOTO 標籤的冒號（<c>Failure:</c>），後面與分號之後一樣是下一句。</summary>
    /// <remarks>
    /// 括號裡的冒號是 <c>JSON_OBJECT('CopyNo':1)</c> 的鍵值，換行才寫的是 sqlcmd 的 <c>:r</c>、<c>:setvar</c>；
    /// <c>SCHEMA::dbo</c> 的兩個冒號是另一種詞元。
    /// </remarks>
    private bool EndsLabel(int colon) =>
        colon >= 1 &&
        tokens[colon].IsPunctuation(":") &&
        tokens[colon - 1].Kind == SqlTokenKind.Identifier &&
        !StartsOnNewLine(tokens[colon - 1].End, tokens[colon].Start, textBeforeToken) &&
        FindUnclosedParenthesis(colon) < 0;

    /// <summary>
    /// 同一行上子句已經寫完一個運算元，接的又是保留字：<c>SET @Failed = 1 GOTO Failure</c>、<c>SELECT 1 RETURN</c>。
    /// </summary>
    /// <remarks>
    /// 保留字當不成別名，運算元之後也接不了動詞，所以不必等換行。<c>END</c> 例外：它也收 CASE，由
    /// <see cref="FindCaseStart"/> 分辨。
    /// </remarks>
    private bool FollowsFinishedClause(SqlKeywordPosition before, int index) =>
        (before & StatementEndPositions) != SqlKeywordPosition.None &&
        MayEndStatement(index - 1) &&
        !tokens[index].IsKeyword("END") &&
        SqlKeywordCatalog.IsReservedIdentifier(tokens[index].Value) &&
        FindUnclosedParenthesis(index - 1) < 0;

    /// <summary>
    /// 從 <paramref name="index"/> 起寫的是一整句的寫法：一句的開頭，或 INSERT 的資料列來源（SELECT、EXEC）。
    /// </summary>
    internal bool OpensStatementText(int index) => IsStatementHead(index) || SuppliesInsertRows(index);

    /// <summary>
    /// <paramref name="index"/> 的 SELECT、EXEC 是 INSERT 要寫入的資料列，不是下一句：
    /// <c>INSERT INTO #Loan⏎SELECT</c>、<c>INSERT #Loan (CopyNo) EXEC dbo.usp_Loans</c>。
    /// </summary>
    /// <remarks>目標寫完還沒有來源時才是；<c>VALUES</c> 已經給了資料列，<c>BULK INSERT</c> 的來源是 FROM 的檔案。</remarks>
    private bool SuppliesInsertRows(int index)
    {
        var token = tokens[index];

        if (!(token.IsKeyword("SELECT") || token.IsKeyword("EXEC") || token.IsKeyword("EXECUTE")) ||
            FindVerb(index - 1) is not (var verb and >= 0) ||
            !tokens[verb].IsKeyword("INSERT") ||
            (verb >= 1 && tokens[verb - 1].IsKeyword("BULK")))
        {
            return false;
        }

        for (var part = verb + 1; part < index; part++)
        {
            if (tokens[part].IsPunctuation("("))
            {
                part = SqlTokenNavigator.SkipParenthesised(tokens, part, index) - 1;
            }
            else if (tokens[part].IsKeyword("VALUES"))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>這個關鍵字能開始一句。</summary>
    private static bool StartsStatement(SqlToken keyword) => SqlKeywordCatalog.StartsStatement(keyword.Value);

    /// <summary>
    /// <paramref name="index"/> 寫的字能開始一句：能開始一句的關鍵字，或沒加引號、不在點號後面的
    /// 語句開頭片語字（<see cref="SqlKeywordCatalog.StartsStatementAsPhrase"/>）。
    /// </summary>
    private bool StartsStatementHere(int index)
    {
        var token = tokens[index];

        return IsBareKeyword(index)
            ? StartsStatement(token)
            : !token.IsQuoted && !(index >= 1 && tokens[index - 1].IsPunctuation(".")) &&
                SqlKeywordCatalog.StartsStatementAsPhrase(token.Value);
    }

    /// <summary>
    /// 沒有子句關鍵字的一句（<c>EXEC</c>、<c>PRINT</c>、<c>DECLARE</c>）可以在 <paramref name="index"/> 結束。
    /// </summary>
    /// <remarks>
    /// 一個運算元寫完：名稱、變數、常值、右括號、ODBC 跳脫的 <c>}</c>、<c>NULL</c> 這種自成一項的字；或這個字本身寫完一整句
    /// （<c>COMMIT</c>、<c>RETURN</c>）；或參數的修飾（<c>EXEC p @Count = @n OUTPUT</c>），DML 的 OUTPUT 後面
    /// 接的是選取清單，不會是能開始一句的字；或變數的型別（<c>DECLARE @Loans CURSOR</c>）。其餘的關鍵字、運算子與逗號之後那一句還沒寫完。
    /// </remarks>
    private bool MayEndStatement(int index)
    {
        var token = tokens[index];

        return token.Kind switch
        {
            SqlTokenKind.Identifier => !IsBareKeyword(index) ||
                SqlKeywordCatalog.EndsItem(token.Value) ||
                SqlKeywordCatalog.EndsStatement(token.Value) ||
                token.IsKeyword("OUTPUT") ||
                (token.IsKeyword("CURSOR") && index >= 1 && tokens[index - 1].Kind == SqlTokenKind.Variable),
            SqlTokenKind.Punctuation => token.IsPunctuation(")"),
            SqlTokenKind.Operator => SqlOdbcEscape.Closes(tokens, index),
            _ => true
        };
    }

    /// <summary>
    /// <paramref name="last"/> 這個字寫完一整句，而且那一句再也接不了語句開頭以外的東西：
    /// <c>BREAK</c>、<c>CHECKPOINT</c>。
    /// </summary>
    /// <remarks>
    /// 哪些字、前一格在哪些位置時算，由產生器判定，見 <see cref="SqlKeywordCatalog.ClosesStatement"/>。
    /// 區塊開頭與區塊的 END 之後也是一句的開頭，前一格落在那裡時照語句開頭查。
    /// </remarks>
    private bool ClosesStatement(int last)
    {
        var keyword = tokens[last].Value;

        if (!SqlKeywordCatalog.EndsStatement(keyword))
        {
            return false;
        }

        var before = KeywordsBefore(last);

        if (before != SqlKeywordPosition.Any && (before & StatementBoundaries) != SqlKeywordPosition.None)
        {
            before |= SqlKeywordPosition.StatementStart;
        }

        return SqlKeywordCatalog.ClosesStatement(keyword, before);
    }

    /// <summary>
    /// 往回第一個能開始一句的字：<paramref name="from"/> 所在的子句屬於哪一個動詞；沒有就是 -1。
    /// </summary>
    /// <remarks>
    /// 動詞不一定是這一句的開頭：<c>INSERT … SELECT</c> 的 SELECT、MERGE 的 <c>THEN UPDATE</c>、
    /// <c>UPDATE t SET</c> 的 SET 都帶著自己的子句，所以問的是能不能開始一句，不問
    /// <see cref="IsStatementHead"/>。它也走不出這一句：這一句的開頭本身就是這種字。
    ///
    /// 能開始一句卻帶不出子句的字不是動詞：<c>WITH</c>（CTE 後面還有自己的動詞，其餘是提示、
    /// 選項與 <c>WITH TIES</c>），以及權限清單的一項（<c>REVOKE SELECT, INSERT ON t FROM u</c>，
    /// 見 <see cref="NamesPermission"/>）。
    ///
    /// 一組括號是一個單位，前面的函式名稱也算在裡面：<c>TOP (5)</c>、<c>IF UPDATE(a)</c> 的 UPDATE
    /// 是函式。其餘能開始一句的字接括號時本身就是動詞：<c>SELECT (a + b) AS x FROM</c>、
    /// <c>RAISERROR (…)</c>、<c>THEN INSERT (a)</c>。分號、沒關上的左括號與配不起來的
    /// 右括號之前是別的東西。
    /// </remarks>
    internal int FindVerb(int from)
    {
        for (var index = from; index >= 0; index--)
        {
            var token = tokens[index];

            if (token.IsPunctuation(")"))
            {
                var open = SqlTokenNavigator.FindOpeningParenthesis(tokens, index);

                if (open < 0)
                {
                    return -1;
                }

                index = open > 0 && IsFunctionName(open - 1) ? open - 1 : open;
                continue;
            }

            if (token.IsPunctuation(";") || token.IsPunctuation("("))
            {
                return -1;
            }

            // 寫完的 CASE … END 是一個運算元，與括號整組跳過同理：它的 END、ELSE 能開始一句，
            // 停在那裡的話 SELECT CASE … END FROM t a 的 FROM 找不到 SELECT，a 就不算資料來源。
            if (token.IsKeyword("END") && FindCaseStart(index) is var caseStart and >= 0)
            {
                index = caseStart;
                continue;
            }

            if (IsVerbCandidate(index) && !token.IsKeyword("WITH") && !NamesPermission(index))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// 沒加引號、不在點號後面、而且能開始一句的關鍵字；不是關鍵字的語句開頭（<c>COPY</c>）要真的是一句的開頭才算：
    /// 它也可能是名稱（<c>FROM Copy c WHERE</c>），一律當動詞的話那裡的 FROM 找不到 SELECT。
    /// </summary>
    private bool IsVerbCandidate(int index) =>
        tokens[index].Kind == SqlTokenKind.Identifier &&
        (IsBareKeyword(index) ? StartsStatement(tokens[index]) : StartsStatementHere(index) && IsStatementHead(index));

    /// <summary>
    /// 游標與前一個詞元之間隔著東西，而且沒有換行。
    /// </summary>
    /// <remarks>
    /// 別名一定寫在同一行，子句與下一個敘述則幾乎總是換行寫——
    /// 這是唯一分得開「他在取別名」與「他在打 WHERE」的線索，因為兩者在文法上
    /// 都成立，而打到一半的 <c>WHE</c> 與別名在剖析器眼中一模一樣。
    ///
    /// 換行的判準與 <see cref="StartsOnNewLine"/> 是同一條，只是方向相反：看的是
    /// 前一個詞元結尾到游標之間的原文，所以區塊註解前面的換行一樣算數。只看游標前
    /// 那一段空白的話，<c>FROM dbo.Loan⏎/* 接續 */ </c> 會被當成同一行的別名位置。
    ///
    /// 中間什麼都沒有時不算：那代表兩個詞元是連著的（<c>'x'|</c>），不是別名的位置。
    /// </remarks>
    private bool StaysOnSameLine()
    {
        if (tokens.Count == 0)
        {
            return false;
        }

        var previousEnd = tokens[tokens.Count - 1].End;

        return previousEnd < textBeforeToken.Length &&
            !StartsOnNewLine(previousEnd, textBeforeToken.Length, textBeforeToken);
    }

    /// <summary>
    /// <paramref name="end"/> 的 <c>END</c> 收的是一個 <c>CASE</c> 時，回傳那個 CASE；否則 -1。
    /// </summary>
    /// <remarks>
    /// END 也收 <c>BEGIN … END</c> 與 <c>BEGIN TRY … END TRY</c>。往回數的路上走到這一句的
    /// 開頭就代表這不是 CASE 的：CASE 是運算式，跨不過語句的界線。
    /// 括號整組跳過，理由與 <see cref="FindAnchorPosition"/> 相同。
    /// </remarks>
    private int FindCaseStart(int end)
    {
        if (end + 1 < tokens.Count &&
            (tokens[end + 1].IsKeyword("TRY") || tokens[end + 1].IsKeyword("CATCH")))
        {
            return -1;
        }

        return FindUnclosedCase(end - 1);
    }

    /// <summary>
    /// <paramref name="from"/> 以前還沒以 END 收掉的 CASE；沒有就是 -1。
    /// </summary>
    /// <remarks>
    /// 停下來的條件與 <see cref="FindCaseStart"/> 相同：語句的界線不會出現在 CASE 裡面。
    /// </remarks>
    private int FindUnclosedCase(int from)
    {
        var depth = 0;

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

            if (token.IsPunctuation(";") || token.IsKeyword("GO") || IsStatementHead(index))
            {
                return -1;
            }

            if (SqlTokenNavigator.ClosesBlock(tokens, index))
            {
                depth++;
            }
            else if (token.IsKeyword("CASE") && depth-- == 0)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// <paramref name="last"/> 是語句區塊的邊界時，之後的位置；不是就回 null。
    /// </summary>
    /// <remarks>
    /// 區塊的開頭與結尾之後都是下一句：<c>BEGIN TRY</c>、<c>BEGIN CATCH</c>、<c>END TRY</c>、
    /// <c>END CATCH</c>，以及 IF 的 <c>ELSE</c>。<c>BEGIN … END</c> 的 END 之後還接得了
    /// ELSE、TRY、CATCH，那是 <see cref="SqlKeywordPosition.BlockEnd"/>。
    ///
    /// CASE 的 ELSE 與 END 不是：還沒以 END 收掉的 CASE 裡的 ELSE 接的是運算式，
    /// 寫完的 CASE … END 由呼叫端先當成運算元處理。
    /// </remarks>
    private SqlKeywordPosition? FindBlockBoundary(int last)
    {
        var token = tokens[last];

        if (token.IsKeyword("TRY") || token.IsKeyword("CATCH"))
        {
            return last >= 1 && (tokens[last - 1].IsKeyword("BEGIN") || tokens[last - 1].IsKeyword("END"))
                ? SqlKeywordPosition.StatementStart
                : null;
        }

        if (token.IsKeyword("ELSE"))
        {
            return FindUnclosedCase(last - 1) < 0 ? SqlKeywordPosition.StatementStart : null;
        }

        return SqlTokenNavigator.ClosesBlock(tokens, last)
            ? SqlKeywordPosition.BlockEnd | SqlKeywordPosition.StatementStart
            : null;
    }

    /// <summary><paramref name="index"/> 緊接 <c>RETURN</c> 或 <c>RETURN (</c>：內嵌資料表值函式回傳的查詢從這裡開始。</summary>
    private bool OpensReturnedQuery(int index) =>
        index >= 1 &&
        (tokens[index - 1].IsKeyword("RETURN") ||
         (index >= 2 && tokens[index - 1].IsPunctuation("(") && tokens[index - 2].IsKeyword("RETURN")));

    /// <summary>
    /// <paramref name="close"/> 的右括號收掉一個 CTE：<c>WITH a AS (…)</c>、<c>WITH a AS (…), b AS (…)</c>。
    /// </summary>
    /// <remarks>
    /// 往回認的形狀是 <c>名稱 [(資料行…)] AS (…)</c>，一路認到開頭的 WITH；
    /// 中間每一個逗號都要是同一種形狀。用迴圈而不是遞迴，理由與
    /// <see cref="SqlTokenNavigator.OpensQuery"/> 相同。
    /// </remarks>
    private bool EndsCommonTableExpression(int close)
    {
        var index = close;

        while (index >= 0 && tokens[index].IsPunctuation(")"))
        {
            var body = SqlTokenNavigator.FindOpeningParenthesis(tokens, index);

            if (body < 2 || !tokens[body - 1].IsKeyword("AS"))
            {
                return false;
            }

            var name = body - 2;

            if (tokens[name].IsPunctuation(")"))
            {
                name = SqlTokenNavigator.FindOpeningParenthesis(tokens, name) - 1;
            }

            if (name < 1 || tokens[name].Kind != SqlTokenKind.Identifier)
            {
                return false;
            }

            if (tokens[name - 1].IsKeyword("WITH"))
            {
                return IsStatementHead(name - 1);
            }

            if (!tokens[name - 1].IsPunctuation(","))
            {
                return false;
            }

            index = name - 2;
        }

        return false;
    }
}
