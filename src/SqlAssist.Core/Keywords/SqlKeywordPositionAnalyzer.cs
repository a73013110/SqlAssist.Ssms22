using System;
using System.Collections.Generic;
using SqlAssist.Core.Completion;
using SqlAssist.Core.Parsing;

namespace SqlAssist.Core.Keywords;

/// <summary>
/// 判斷游標落在 <see cref="SqlKeywordPosition"/> 的哪一個位置。
/// </summary>
/// <remarks>
/// 與 <c>tools/SqlAssist.KeywordGenerator/Data/PositionTemplates.cs</c> 的樣板是一對的：產生器決定「哪些關鍵字
/// 可以出現在這個位置」，這裡決定「游標現在在哪個位置」。兩邊的粒度必須一致，
/// 因此樣板一律切在前一個詞元之後，這裡也只看前一個詞元加上最近的子句關鍵字。
///
/// 「最近的子句關鍵字」不是往回數詞元就找得到的，往回的路上有兩個結構要認：
///
/// <list type="bullet">
/// <item><b>括號群組</b>是一個完整的運算元，要整組跳過。把它當成一般詞元往裡面走，
/// 撈到的是子查詢自己的子句——<c>FROM (… ON a = b) x</c> 會判成「JOIN 條件之後」，
/// 於是 WHERE 從清單裡消失。</item>
/// <item><b>逗號</b>代表清單再來一項，位置回到清單的<b>起點</b>而不是尾端。
/// 判成尾端的話 <c>SELECT a, </c> 之後列的是 FROM、INTO、ORDER，
/// 而 CASE、CONVERT 這些真的能寫在那裡的字反而不見。</item>
/// </list>
///
/// 判不出來時回傳 <see cref="SqlKeywordPosition.Any"/>。分不出位置的代價是清單多幾個字，
/// 猜錯位置的代價是使用者要的關鍵字消失——後者嚴重得多。
///
/// 「這一格是使用者自己取的名字」是另一個軸，放在 <see cref="SqlCaretPosition.Slot"/>，
/// 見 <see cref="AfterGroup"/>、<see cref="IntroducesAlias"/>、<see cref="IsUnaliasedItem"/>
/// 與 <see cref="TryResolveNewName"/>。
///
/// 往回找的每一條路都停在同一個地方：游標所在那一句的開頭，見 <see cref="IsStatementHead"/>。
/// 一次分析一個執行個體，記住已經判過的語句開頭，並帶著原文——隱含的語句界線要看換行。
/// </remarks>
public sealed partial class SqlKeywordPositionAnalyzer
{
    /// <summary>前一個詞元是這些關鍵字時，位置可以直接決定。</summary>
    private static readonly Dictionary<string, SqlKeywordPosition> AfterKeyword =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // GO 是批次分隔符，之後必然是新批次的開頭。
            ["GO"] = SqlKeywordPosition.StatementStart,

            ["SELECT"] = SqlKeywordPosition.SelectList,

            ["FROM"] = SqlKeywordPosition.DataSource,
            ["JOIN"] = SqlKeywordPosition.DataSource,
            ["INTO"] = SqlKeywordPosition.DataSource,
            ["UPDATE"] = SqlKeywordPosition.DataSource,
            ["APPLY"] = SqlKeywordPosition.DataSource,

            ["WHERE"] = SqlKeywordPosition.Predicate,
            ["ON"] = SqlKeywordPosition.Predicate,
            ["HAVING"] = SqlKeywordPosition.Predicate,
            ["WHEN"] = SqlKeywordPosition.Predicate,
            ["AND"] = SqlKeywordPosition.Predicate,
            ["OR"] = SqlKeywordPosition.Predicate,

            // NOT 與 ON 同一條理由：文法允許兩個位置就報兩個，不必挑一個猜。
            // WHERE NOT | 開的是一個述詞，而 x NOT | 是運算子的一半——IN、LIKE、
            // BETWEEN 都掛在 ExpressionTail，只給述詞起點的症狀是
            // a.Big5Code NOT | 之後打不出 IN。
            ["NOT"] = SqlKeywordPosition.Predicate | SqlKeywordPosition.ExpressionTail,

            ["ORDER"] = SqlKeywordPosition.ByAnchor,
            ["GROUP"] = SqlKeywordPosition.ByAnchor,

            ["CREATE"] = SqlKeywordPosition.DdlObject,
            ["ALTER"] = SqlKeywordPosition.DdlObject,
            ["DROP"] = SqlKeywordPosition.DdlObject,

            ["BEGIN"] = SqlKeywordPosition.BlockStart,
            ["SET"] = SqlKeywordPosition.SetTarget,
            ["INSERT"] = SqlKeywordPosition.InsertTarget
        };

    /// <summary>
    /// 前一個詞元是識別字或一整組括號時，往回找最近的子句關鍵字來決定位置。
    /// </summary>
    /// <remarks>
    /// <c>BY</c> 不在這裡：它要看再前面是 ORDER 還是 GROUP，單獨出現沒有意義。
    ///
    /// <c>ON</c> 給的是兩個位置的聯集，因為 JOIN 條件寫完之後同時是
    /// 「述詞的尾端」（還能接 AND、OR）與「資料來源的尾端」（還能接 WHERE、
    /// 另一個 JOIN、GROUP、ORDER）。只給 <see cref="SqlKeywordPosition.ExpressionTail"/>
    /// 的話 WHERE 永遠不會出現——那正是「INNER JOIN 的 ON 寫完之後打不出 WHERE」。
    /// 位置本來就是旗標，文法允許兩個就報兩個，不必挑一個猜。
    ///
    /// <c>SET</c> 是同一件事的第二次：<c>UPDATE t SET a = 1 </c> 之後接得了
    /// <c>WHERE</c>、<c>FROM</c>、<c>OUTPUT</c>、<c>OPTION</c>，那一整組字掛在
    /// <see cref="SqlKeywordPosition.UpdateSetTail"/>——只給述詞尾端的症狀就是
    /// <c>UPDATE</c> 寫到一半打不出 <c>WHERE</c>。SET 選項（<c>SET NOCOUNT </c>、
    /// <c>SET NOCOUNT ON </c>）不走這裡，見 <see cref="FindSetOptionPart"/>。
    ///
    /// <c>MERGE</c> 與 <c>USING</c> 的目標和來源與 FROM 的資料來源同一種東西：
    /// 寫完之後同樣接得了別名，接著是 USING、ON。
    ///
    /// ORDER BY 與 GROUP BY 以兩個字的形式出現：錨點其實是 <c>BY</c>，要看前一個字才分得出
    /// 是哪一個子句，見 <see cref="FindAnchorPosition"/>。
    ///
    /// <c>IF</c>、<c>WHILE</c> 的條件寫完之後是主體那一句的開頭，也還能接 <c>AND</c>、<c>OR</c>。
    /// 語句開頭只屬於條件那一層，限制見 <see cref="FindAnchorPosition"/>。
    /// </remarks>
    private static readonly Dictionary<string, SqlKeywordPosition> ClauseAnchors =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["SELECT"] = SqlKeywordPosition.SelectListTail,

            ["FROM"] = SqlKeywordPosition.TableSourceTail,
            ["JOIN"] = SqlKeywordPosition.TableSourceTail,
            ["INTO"] = SqlKeywordPosition.TableSourceTail,
            ["UPDATE"] = SqlKeywordPosition.TableSourceTail,
            ["APPLY"] = SqlKeywordPosition.TableSourceTail,
            ["MERGE"] = SqlKeywordPosition.TableSourceTail,
            ["USING"] = SqlKeywordPosition.TableSourceTail,

            ["ON"] = SqlKeywordPosition.TableSourceTail | SqlKeywordPosition.ExpressionTail,

            ["WHERE"] = SqlKeywordPosition.ExpressionTail,
            ["HAVING"] = SqlKeywordPosition.ExpressionTail,
            ["SET"] = SqlKeywordPosition.ExpressionTail | SqlKeywordPosition.UpdateSetTail,

            [OrderBy] = SqlKeywordPosition.OrderByTail,
            [GroupBy] = SqlKeywordPosition.GroupByTail,

            ["IF"] = SqlKeywordPosition.ExpressionTail | SqlKeywordPosition.StatementStart,
            ["WHILE"] = SqlKeywordPosition.ExpressionTail | SqlKeywordPosition.StatementStart
        };

    /// <summary>
    /// 逗號之後回到子句的起點；<see cref="ClauseAnchors"/> 認得而這裡沒有的，
    /// 一律不猜。
    /// </summary>
    /// <remarks>
    /// 不直接沿用 <see cref="AfterKeyword"/>：那裡是「緊接在這個字後面」，這裡是
    /// 「這一串清單的下一項」，<c>UPDATE</c>、<c>INTO</c> 這些字只有前一種。
    ///
    /// <c>SET</c> 兩種都是同一格：<c>UPDATE t SET a = 1, </c> 與 <c>SET </c> 一樣是
    /// 指派清單的起點。資料行由 <c>SqlColumnOwner</c> 認出所屬的資料表，
    /// 這一格的關鍵字（<c>ROWCOUNT</c> 這些）在那裡被資料行目標換掉。
    ///
    /// 沒有 <c>ON</c>：聯結條件不是清單，<c>FROM a JOIN b ON a.Id = b.Id, |</c> 的逗號屬於 FROM。
    /// </remarks>
    private static readonly Dictionary<string, SqlKeywordPosition> ListAnchors =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["SELECT"] = SqlKeywordPosition.SelectList,

            ["FROM"] = SqlKeywordPosition.DataSource,
            ["JOIN"] = SqlKeywordPosition.DataSource,
            ["INTO"] = SqlKeywordPosition.DataSource,
            ["APPLY"] = SqlKeywordPosition.DataSource,

            ["WHERE"] = SqlKeywordPosition.Predicate,
            ["HAVING"] = SqlKeywordPosition.Predicate,
            ["SET"] = SqlKeywordPosition.SetTarget,

            // 下一項仍然是欄位。
            [OrderBy] = SqlKeywordPosition.OrderByColumn,
            [GroupBy] = SqlKeywordPosition.OrderByColumn
        };

    /// <summary>ORDER BY 在錨點表裡的鍵。</summary>
    private const string OrderBy = "ORDER BY";

    /// <summary>GROUP BY 在錨點表裡的鍵。</summary>
    private const string GroupBy = "GROUP BY";

    /// <summary>語句可以從這些位置開始：語句開頭、區塊開頭與區塊的 END 之後。</summary>
    private const SqlKeywordPosition StatementBoundaries =
        SqlKeywordPosition.StatementStart | SqlKeywordPosition.BlockStart | SqlKeywordPosition.BlockEnd;

    /// <summary>判斷語句開頭時，往前一句再問一次前一格的層數上限。</summary>
    /// <remarks>
    /// 一連串沒有子句關鍵字的敘述（幾千行的 <c>EXEC</c>、<c>DECLARE</c>）會一句接一句往前問；
    /// 不設上限的話堆疊深度跟著指令碼長度走。超過時前一格當成判不出來（<see cref="SqlKeywordPosition.Any"/>），
    /// 那一句於是可能在這裡結束——語句切短了，清單多幾個字，不會少。
    /// </remarks>
    private const int MaxNesting = 16;

    private readonly IReadOnlyList<SqlToken> tokens;
    private readonly string textBeforeToken;

    /// <summary>判過的語句開頭；同一個詞元會被好幾條往回的路問到。</summary>
    private readonly Dictionary<int, bool> heads = new();

    /// <summary>判過「比對到的片語說這一句寫到這個詞元就完整」的詞元；理由同 <see cref="heads"/>。</summary>
    private readonly Dictionary<int, bool> phraseEnds = new();

    private int nesting;

    /// <summary>每個位置還沒關上的左括號，第一次問才算，見 <see cref="FindUnclosedParenthesis"/>。</summary>
    private int[]? unclosedParentheses;

    /// <summary>見 <see cref="FirstTriggerOptions"/>。</summary>
    private int? firstTriggerOptions;

    private SqlKeywordPositionAnalyzer(IReadOnlyList<SqlToken> tokens, string textBeforeToken)
    {
        this.tokens = tokens;
        this.textBeforeToken = textBeforeToken;
    }

    /// <summary>
    /// 問整份指令碼的語句界線與 FROM 的歸屬，見 <see cref="SqlStatementBoundaries"/>。
    /// </summary>
    /// <remarks>
    /// 這兩個問題只往回看，所以 <paramref name="text"/> 可以是整份指令碼：
    /// 詞元之後的文字不影響前面的答案。
    /// </remarks>
    internal static SqlKeywordPositionAnalyzer ForScript(IReadOnlyList<SqlToken> tokens, string text) =>
        new(tokens, text);

    /// <summary>
    /// 分析游標所在的位置。
    /// </summary>
    /// <param name="textBeforeToken">
    /// 游標前方的文字，且不含正在輸入的那個詞元——位置由「前一個完整的詞元」決定，
    /// 打到一半的字不算數。
    /// </param>
    /// <returns>
    /// 文法允許的位置，以及這一格是不是使用者自己取的名字。
    /// </returns>
    public static SqlCaretPosition Analyze(string textBeforeToken)
    {
        if (textBeforeToken is null)
        {
            throw new ArgumentNullException(nameof(textBeforeToken));
        }

        return Analyze(SqlTokenizer.Tokenize(textBeforeToken), textBeforeToken);
    }

    /// <summary>
    /// 同上，但由呼叫端交出已經分析好的詞元。
    /// </summary>
    /// <remarks>
    /// 上下文分析同一段文字還要問別的問題（例如「這裡是不是型別的位置」），
    /// 各自再分析一次的話，每按一鍵就把游標前的整份指令碼掃兩遍。
    /// <paramref name="textBeforeToken"/> 仍然要傳：換行的位置只有原文有。
    /// </remarks>
    public static SqlCaretPosition Analyze(
        IReadOnlyList<SqlToken> tokens,
        string textBeforeToken)
    {
        if (tokens is null)
        {
            throw new ArgumentNullException(nameof(tokens));
        }

        if (textBeforeToken is null)
        {
            throw new ArgumentNullException(nameof(textBeforeToken));
        }

        var analyzer = new SqlKeywordPositionAnalyzer(tokens, textBeforeToken);
        var caret = analyzer.AnalyzeClause();
        var listAnchor = caret.Keywords != SqlKeywordPosition.Any &&
            (caret.Keywords & SqlKeywordPosition.OptionItem) != SqlKeywordPosition.None
                ? analyzer.FindPhraseListAnchor(tokens.Count - 1)
                : -1;
        var phrase = SqlClausePhraseCatalog.Match(analyzer, tokens, textBeforeToken, caret.Keywords, listAnchor);
        var keywords = OpensOperand(phrase, caret.Keywords) ? SqlKeywordPosition.Any : caret.Keywords;

        return new SqlCaretPosition(keywords, caret.Slot, phrase, analyzer.StartsBatch(), caret.NewNameQualifier);
    }

    /// <summary>
    /// 片語以一個字結尾、那一格不封閉，位置分析卻把那個字讀成寫完的運算元：那裡是運算式的開頭。
    /// </summary>
    /// <remarks>
    /// 不是關鍵字的片語字在位置分析眼中是名稱：<c>AI_GENERATE_EMBEDDINGS(x USE MODEL m PARAMETERS </c> 的 PARAMETERS
    /// 讀成 m 的別名，位置成了運算元之後，函式一個都列不出來。片語是更靠近游標的答案，由它改正。
    /// 不看名稱格（<see cref="SqlClausePhrase.TakesName"/>）：剖析器在那一格不收常值、收函式，產生器判成名稱格；
    /// 真的名稱格落在運算式裡時，多列的只是函式。
    /// </remarks>
    private static bool OpensOperand(SqlClausePhraseMatch? phrase, SqlKeywordPosition keywords) =>
        phrase is { IsCertain: true, IsClosed: false, Phrase.LastWord: { Length: > 0 } word } &&
        (char.IsLetter(word[0]) || word[0] == '_') &&
        (keywords & SqlKeywordPosition.OperandTail) != SqlKeywordPosition.None;

    /// <summary>同一個批次裡游標前面還沒有任何詞元。</summary>
    /// <remarks>
    /// 批次的開頭是語句界線的一種，只是更強：省略 EXEC 的程序呼叫只在這裡合法。
    /// 詞法分析只把 ScriptDom 判定的批次分隔回報成 <c>GO</c> 關鍵字，名為 GO 的欄位不算。
    /// </remarks>
    private bool StartsBatch()
    {
        return tokens.Count == 0 || tokens[tokens.Count - 1].IsKeyword("GO");
    }

    /// <summary>
    /// <paramref name="index"/> 的詞元前面那一格是什麼位置。
    /// </summary>
    /// <remarks>
    /// 子句片語的 <see cref="SqlClausePhrase.After"/> 問的就是這個：<c>UPDATE t SET </c> 的 SET
    /// 前面是資料來源尾端，接的是資料行，不是工作階段選項。判法與游標處的位置分析同一條，
    /// 子句寫完又換了行時一樣補上語句開頭——但只在這個字真的開始一句時（<see cref="IsStatementHead"/>）。
    /// </remarks>
    internal static SqlKeywordPosition PositionBefore(IReadOnlyList<SqlToken> tokens, int index, string textBeforeToken)
    {
        return index <= 0
            ? SqlKeywordPosition.StatementStart
            : new SqlKeywordPositionAnalyzer(tokens, textBeforeToken).PositionBefore(index);
    }

    /// <summary>同上，由這個分析器回答；語句開頭的判準問片語時走這裡，判過的開頭不必重算。</summary>
    internal SqlKeywordPosition PositionBefore(int index)
    {
        if (index <= 0)
        {
            return SqlKeywordPosition.StatementStart;
        }

        // 開本體的 AS 之前，模組的標頭一定寫完了：參數清單、RETURNS 型別、觸發程序的動作之後位置分析多半判不出來，
        // 標頭寫完的那一格只在 WITH 選項之後回報得出。以 AS 為第一個字的片語（AS EXTERNAL NAME）要的就是這一格。
        if (tokens[index].IsKeyword("AS") && OpensModuleBody(index))
        {
            return SqlKeywordPosition.ModuleHeader;
        }

        // INSERT … EXEC 的 EXEC 不是一句的開頭，寫法卻是整句的：EXEC 之後收變數、WITH 收同一份選項。
        if (SuppliesInsertRows(index))
        {
            return SqlKeywordPosition.StatementStart;
        }

        var before = KeywordsBefore(index);
        var position = AddStatementEnd(before, index - 1, tokens[index].Start);

        // 前一句判不出位置（清單片語寫完一項：CREATE CREDENTIAL c WITH IDENTITY = 'x'），換了行又寫一句的開頭，
        // 這一格就是語句開頭：只回 Any 的話這一句的片語永遠只比對到可能，CREATE CREDENTIAL c WITH 之後的清單也認不出來。
        if (before == SqlKeywordPosition.Any)
        {
            return IsStatementHead(index) && StartsOnNewLine(tokens[index - 1].End, tokens[index].Start, textBeforeToken)
                ? SqlKeywordPosition.StatementStart
                : position;
        }

        // 換行只說下一句「可能」從這裡開始；這個字自己是不是開頭，問語句開頭的判準。
        // UPDATE t⏎SET 的 SET 是資料行指派，當成開頭的話片語會列出 NOCOUNT 這些工作階段選項。
        return (before & SqlKeywordPosition.StatementStart) == SqlKeywordPosition.None &&
            !IsStatementHead(index)
                ? position & ~SqlKeywordPosition.StatementStart
                : position;
    }

    /// <summary><paramref name="index"/> 的詞元前面那一格的位置，不含換行補上的語句開頭。</summary>
    /// <remarks>
    /// 往前一句再問一次的入口都走這裡，層數由 <see cref="MaxNesting"/> 擋住。
    /// </remarks>
    private SqlKeywordPosition KeywordsBefore(int index)
    {
        if (index <= 0)
        {
            return SqlKeywordPosition.StatementStart;
        }

        if (nesting >= MaxNesting)
        {
            return SqlKeywordPosition.Any;
        }

        nesting++;

        try
        {
            return AnalyzeAt(index - 1, followAlias: true).Keywords;
        }
        finally
        {
            nesting--;
        }
    }

    private SqlCaretPosition AnalyzeClause()
    {
        var last = tokens.Count - 1;
        var caret = AnalyzeAt(last, followAlias: true);

        // 名字那一格前面的換行不代表下一句開始了：名字本身還沒寫。
        if (caret.Slot != SqlCompletionSlot.Grammar)
        {
            return caret;
        }

        // 沒有 AS 的別名可能是名字。這一支放在最後而不是併進 AnalyzeAt：
        // 它要看的是原文裡的換行，而詞元串流沒有那個資訊。別名寫完之後接的位置
        // 與不寫別名時一樣（選取清單尾端、資料來源尾端），所以關鍵字位置原樣留著——
        // SELECT PublCode FR 仍然列得出 FROM。
        var keywords = AddStatementEnd(caret.Keywords, last, textBeforeToken.Length);

        return StaysOnSameLine() && IsUnaliasedItem(last, caret.Keywords)
            ? new SqlCaretPosition(keywords, SqlCompletionSlot.MaybeName)
            : new SqlCaretPosition(keywords);
    }

    /// <summary>
    /// <paramref name="from"/> 以前還沒關上的左括號；沒有就是 -1。答案與
    /// <see cref="SqlTokenNavigator.FindUnclosedParenthesis"/> 相同。
    /// </summary>
    /// <remarks>
    /// 語句開頭的判準每一次都要問，而往回找一次最壞要走到指令碼開頭：整份指令碼的範圍分析
    /// 會問遍每一句的開頭，那就是平方。一趟算完所有位置之後每次都是查表。
    /// </remarks>
    internal int FindUnclosedParenthesis(int from)
    {
        if (from < 0 || tokens.Count == 0)
        {
            return -1;
        }

        unclosedParentheses ??= SqlTokenNavigator.MapUnclosedParentheses(tokens);
        return unclosedParentheses[Math.Min(from, tokens.Count - 1)];
    }

    /// <summary>
    /// 沒加引號、而且是關鍵字的識別字；點號後面那一段是名稱，不算。
    /// </summary>
    private bool IsBareKeyword(int index)
    {
        var token = tokens[index];

        return !token.IsQuoted &&
            !(index >= 1 && tokens[index - 1].IsPunctuation(".")) &&
            SqlKeywordCatalog.IsKeyword(token.Value);
    }

    /// <summary>
    /// 分析 <paramref name="last"/> 這個詞元之後的位置。
    /// </summary>
    /// <param name="followAlias">
    /// 允許為了判斷 <c>AS</c> 是不是別名而再往前看一格。這一層只有一層：
    /// <c>AS AS</c> 這種寫不出來的東西不該讓分析器把堆疊用完。往前一句再問的遞迴
    /// 另由 <see cref="KeywordsBefore"/> 擋住層數。
    /// </param>
    /// <param name="qualified">游標那個名稱已經寫了限定字，<paramref name="last"/> 在整個名稱之前。</param>
    private SqlCaretPosition AnalyzeAt(
        int last,
        bool followAlias,
        bool qualified = false)
    {
        if (last < 0)
        {
            return new SqlCaretPosition(SqlKeywordPosition.StatementStart);
        }

        // TOP 的引數要排在括號之前問：TOP (10) 的右括號不是一個算完的運算元。
        // SELECT 的之後仍是選取清單的起點，另外接得了 PERCENT、WITH TIES；WITH TIES 寫完就不再接。
        // DML 的回到動詞之後那一格，PERCENT 由片語給。
        if (FindTopClauseOwner(last) is var topOwner and >= 0)
        {
            if (!tokens[topOwner].IsKeyword("SELECT"))
            {
                return AnalyzeAt(topOwner, followAlias);
            }

            return new SqlCaretPosition(tokens[last].IsKeyword("TIES")
                ? SqlKeywordPosition.SelectList
                : SqlKeywordPosition.SelectList | SqlKeywordPosition.TopClauseTail);
        }

        // FOR PATH、FOR SYSTEM_TIME … 是資料表名稱的後綴，寫完之後的位置與名稱之後相同。
        if (FindTableNameSuffix(last) is var suffix and >= 1)
        {
            return AnalyzeAt(suffix - 1, followAlias);
        }

        var token = tokens[last];

        if (token.IsPunctuation(")"))
        {
            var group = AfterGroup(last);

            return group.Slot == SqlCompletionSlot.Grammar
                ? new SqlCaretPosition(AddOperandTail(group.Keywords, last))
                : group;
        }

        // 尾端的點號是使用者正在打的那個名稱的一部分（dbo.、a.），不是一個算完的
        // 運算元：位置由整個名稱之前的東西決定，與名稱只打了一半沒有關係。
        // 少了這一條，限定字之後一律是 Any——症狀是 FROM a, dbo. 在位置上與
        // SELECT dbo. 沒有差別，而前者要的只有資料來源。
        //
        // 前面不是識別字時照舊：LibArchive.. 的空段不是限定字，而 1.5 的小數點
        // 根本走不到這裡——詞法分析把它掃成一個數值詞元。
        if (token.IsPunctuation(".") &&
            last >= 1 &&
            tokens[last - 1].Kind == SqlTokenKind.Identifier)
        {
            return AnalyzeAt(
                SqlTokenNavigator.SkipQualifiedNameBackward(tokens, last - 1) - 1,
                followAlias,
                qualified: true);
        }

        // 加引號的識別字是名稱不是關鍵字：[AS] 之後不是別名位置。
        if (followAlias &&
            token.Kind == SqlTokenKind.Identifier &&
            !token.IsQuoted &&
            token.IsKeyword("AS"))
        {
            if (IntroducesAlias(last, out var afterAlias))
            {
                return new SqlCaretPosition(afterAlias, SqlCompletionSlot.Name);
            }

            return new SqlCaretPosition(OpensModuleBody(last)
                ? SqlKeywordPosition.StatementStart
                : SqlKeywordPosition.Any);
        }

        if (TryResolveNewName(last, qualified, out var named))
        {
            return named;
        }

        // 資料行定義的起點可能是新資料行的名稱，也可能是 CONSTRAINT、PRIMARY KEY——
        // ALTER TABLE t ADD 與 CREATE TABLE t ( 都是這種格子，同一條規則；
        // 兩者接得了的關鍵字不一樣，所以是兩個位置。結果集的資料行定義只寫得出名稱。
        var keywords = KeywordsAfter(last);

        return keywords switch
        {
            SqlKeywordPosition.AlterTableAdd or SqlKeywordPosition.ColumnDefinition => new SqlCaretPosition(keywords, SqlCompletionSlot.MaybeName),
            SqlKeywordPosition.ResultSetColumn => new SqlCaretPosition(keywords, SqlCompletionSlot.Name),
            _ => new SqlCaretPosition(AddOperandTail(keywords, last))
        };
    }

    /// <summary>
    /// <paramref name="last"/> 這個詞元之後接得了哪些關鍵字；
    /// 括號、限定字與 <c>AS</c> 由 <see cref="AnalyzeAt"/> 先處理。
    /// </summary>
    private SqlKeywordPosition KeywordsAfter(int last)
    {
        var token = tokens[last];

        if (token.IsPunctuation(";") || EndsLabel(last))
        {
            return SqlKeywordPosition.StatementStart;
        }

        // 要排在逗號、WHEN 與「認得但沒有對應位置」之前：那幾條會把這些格子當成清單、述詞或 Any。
        if (FindStatementSlot(last) is { } slot)
        {
            return slot;
        }

        // 資料行定義清單的開頭與逗號之後。逗號要先問這一條：往回找清單錨點時會穿過
        // 那個左括號，走到 CREATE 之前的別的子句。
        if ((token.IsPunctuation("(") && OpensColumnDefinitions(last)) ||
            (token.IsPunctuation(",") &&
             OpensColumnDefinitions(FindUnclosedParenthesis(last - 1))))
        {
            return SqlKeywordPosition.ColumnDefinition;
        }

        // ALTER TABLE t ADD a int, | 是新增清單的下一項，與 ADD 之後同一格。
        if (token.IsPunctuation(",") && ContinuesAlterTableAdd(last))
        {
            return SqlKeywordPosition.AlterTableAdd;
        }

        // 游標查詢 FOR UPDATE OF 之後與清單的逗號之後是一個資料行：OF 沒有對應的位置，逗號往回會借到查詢的 FROM。
        // 寫完一項這一句就寫完了，與 SET 選項的值同一種結尾；同一句還接得了的 OPTION 由片語給。往回借到 UPDATE 的話是資料來源尾端，
        // 列的是 WHERE、JOIN。
        if (SqlCursorDeclaration.ListsUpdateColumns(tokens, last))
        {
            return SqlKeywordPosition.OrderByColumn;
        }

        if (SqlTokenNavigator.IsNamePart(token) &&
            SqlCursorDeclaration.ListsUpdateColumns(tokens, SqlTokenNavigator.SkipQualifiedNameBackward(tokens, last) - 1))
        {
            return SqlKeywordPosition.StatementStart;
        }

        // SELECT a, | 與 FROM a, | 都是清單再來一項，位置回到清單的起點。
        // ORDER BY a, | 也一樣：下一項仍然是欄位。
        if (token.IsPunctuation(","))
        {
            return FindAnchorPosition(last - 1, ListAnchors);
        }

        // OVER (、WINDOW w AS ( 之後是 PARTITION、ORDER 或基底視窗的名稱。
        if (token.IsPunctuation("(") && SqlWindowClause.OpensSpecification(tokens, last))
        {
            return SqlKeywordPosition.WindowSpecification;
        }

        // WINDOW w 之後只有 AS；名稱可以加方括號，排在「加引號的是名稱」那幾條之前。
        if (SqlWindowClause.NamesDefinition(tokens, last))
        {
            return SqlKeywordPosition.WindowName;
        }

        // {fn NOW()} 是一個算完的運算元，與一整組括號同一個道理。
        if (SqlOdbcEscape.Closes(tokens, last))
        {
            return FindClausePosition(last - 1);
        }

        if (token.Kind is SqlTokenKind.Punctuation or SqlTokenKind.Operator)
        {
            return SqlKeywordPosition.Any;
        }

        // SET 選項要排在 AfterKeyword 之前：SET ANSI_NULLS ON 的 ON 是選項值，
        // 交給那一條的話會被當成 JOIN 的 ON，下一行打 GO 只剩 GROUPING 這種字。
        switch (FindSetOptionPart(last))
        {
            case SetOptionPart.Name:
                return SqlKeywordPosition.SetOptionValue;
            case SetOptionPart.Value:
                // 選項值寫完，這一句就結束了：SET 選項沒有可以續寫的子句。
                return SqlKeywordPosition.StatementStart;
        }

        // 加引號的識別字是名稱不是關鍵字：[FROM] 之後不是資料來源位置。
        if (token.Kind == SqlTokenKind.Identifier && !token.IsQuoted)
        {
            // 游標、備份裝置與主體前面的 FROM、變數清單前面的 INTO 不接資料來源，這裡判不出位置；
            // 游標名稱前的 GLOBAL 也是。
            if (((token.IsKeyword("FROM") || token.IsKeyword("INTO")) && !IntroducesDataSource(last)) ||
                IntroducesCursor(last))
            {
                return SqlKeywordPosition.Any;
            }

            // 等號之後的 ON 也是選項值（ONLINE = ON、ACCENT_SENSITIVITY = ON），不是 JOIN 的 ON：值寫完判不出位置，
            // 換下一句由語句界線認。當成 JOIN 的 ON 的話之後是述詞，同一行接著寫的下一句認不出開頭。
            // WITH 清單一項的第一個字之後不寫等號的 ON 同理（CREATE DATABASE d WITH TRUSTWORTHY ON）。
            if (token.IsKeyword("ON") && last >= 1 &&
                ((tokens[last - 1].Kind == SqlTokenKind.Operator && tokens[last - 1].Value == "=") || EndsWithOptionItem(last)))
            {
                return SqlKeywordPosition.Any;
            }

            // 安全性原則的作業（AFTER INSERT）寫完是一項寫完：當成 INSERT 的話之後是插入目標。
            if (NamesBlockOperation(last))
            {
                return SqlKeywordPosition.Any;
            }

            if (AfterKeyword.TryGetValue(token.Value, out var position))
            {
                return position;
            }

            if (OpensReceiveList(last))
            {
                return SqlKeywordPosition.SelectList;
            }

            if (IsOrderOrGroupBy(last))
            {
                return SqlKeywordPosition.OrderByColumn;
            }

            // ALTER TABLE 的三個位置要排在「認得但沒有對應位置」之前：ADD 與 COLUMN
            // 都是目錄認得的關鍵字，讓那一條先接走的話這裡永遠回 Any。
            if (TryResolveAlterTable(last, out var alterPosition))
            {
                return alterPosition;
            }

            // CASE … END 是一個算完的運算元，與一整組括號同一個道理。
            if (token.IsKeyword("END") && FindCaseStart(last) is var caseStart and >= 0)
            {
                return FindClausePosition(caseStart - 1);
            }

            if (FindBlockBoundary(last) is { } boundary)
            {
                return boundary;
            }

            if (ClosesStatement(last))
            {
                return SqlKeywordPosition.StatementStart;
            }

            // NULL、CURRENT_USER、DESC 本身就把那一項寫完，之後與識別字之後相同。
            if (SqlKeywordCatalog.EndsItem(token.Value))
            {
                return FindClausePosition(last - 1);
            }

            if (SqlKeywordCatalog.IsKeyword(token.Value))
            {
                // 認得但沒有對應位置的關鍵字（THEN、CASE 的 ELSE…），不猜。
                return SqlKeywordPosition.Any;
            }
        }

        // 變數也走這裡：@x 之後是一個算完的運算元。
        return FindClausePosition(last);
    }

    /// <summary>SET 選項裡，游標前一個詞元屬於哪一段。</summary>
    private enum SetOptionPart
    {
        /// <summary>不在 SET 選項裡，或選項名稱還沒寫完。</summary>
        None,

        /// <summary>選項名稱剛寫完：<c>SET NOCOUNT </c>。</summary>
        Name,

        /// <summary>選項值已經寫了：<c>SET NOCOUNT ON </c>。</summary>
        Value
    }

    /// <summary>
    /// <paramref name="last"/> 落在 SET 選項的名稱還是值裡：<c>SET NOCOUNT </c>、
    /// <c>SET IDENTITY_INSERT dbo.t </c>、<c>SET TRANSACTION ISOLATION LEVEL </c> 是名稱剛寫完，
    /// <c>SET NOCOUNT ON </c>、<c>SET ROWCOUNT 10 </c>、<c>… LEVEL READ COMMITTED </c> 是值已經寫了。
    /// </summary>
    /// <remarks>
    /// 名稱從 SET 後面第一個字開始（可以是關鍵字），接著穿過不是關鍵字的名稱、點號與
    /// 選項清單的逗號（<c>SET ANSI_NULLS, QUOTED_IDENTIFIER </c>）；其後的關鍵字、數值、
    /// 字串或變數起是值。這條切法照的是剖析器：接 ON／OFF 的選項（NOCOUNT、ANSI_NULLS、
    /// XACT_ABORT）在 ScriptDom 裡是一般識別字，有自己文法的（ROWCOUNT、IDENTITY_INSERT、
    /// TRANSACTION、STATISTICS）才是關鍵字——所以名稱停在關鍵字上時還沒寫完
    /// （<c>SET IDENTITY_INSERT </c> 之後要的是資料表），不是選項值的位置。
    ///
    /// 識別字的值（<c>SET DATEFORMAT dmy</c>、<c>ALTER DATABASE x SET RECOVERY SIMPLE</c>）與
    /// 名稱的延續（<c>SET IDENTITY_INSERT t</c>）在詞元上分不開，一律算名稱；那種值寫完再換行時
    /// 由 <see cref="AddStatementStartOnNewLine"/> 補上語句開頭。
    ///
    /// SET 要是 <paramref name="last"/> 所屬的動詞（<see cref="FindVerb"/>），中間只有名稱與值寫得出的
    /// 詞元：<c>SET NOCOUNT ON SELECT a FROM t </c> 的 <c>t</c> 屬於 SELECT。
    /// SET 本身還要是選項的 SET，見 <see cref="IntroducesOptions"/>。
    /// </remarks>
    private SetOptionPart FindSetOptionPart(int last)
    {
        if (!CanBelongToSetOption(tokens[last]))
        {
            return SetOptionPart.None;
        }

        var set = FindVerb(last);

        if (set < 0 ||
            set == last ||
            !tokens[set].IsKeyword("SET") ||
            tokens[set + 1].Kind != SqlTokenKind.Identifier)
        {
            return SetOptionPart.None;
        }

        for (var index = set + 1; index < last; index++)
        {
            if (!CanBelongToSetOption(tokens[index]))
            {
                return SetOptionPart.None;
            }
        }

        if (!IntroducesOptions(set))
        {
            return SetOptionPart.None;
        }

        var nameEnd = set + 1;

        while (nameEnd < last)
        {
            var next = tokens[nameEnd + 1];

            if (next.IsPunctuation(".") ||
                (next.Kind == SqlTokenKind.Identifier && !IsBareKeyword(nameEnd + 1)))
            {
                nameEnd++;
            }
            else if (next.IsPunctuation(",") &&
                     nameEnd + 2 <= last &&
                     tokens[nameEnd + 2].Kind == SqlTokenKind.Identifier)
            {
                nameEnd += 2;
            }
            else
            {
                break;
            }
        }

        if (last > nameEnd)
        {
            return SetOptionPart.Value;
        }

        return IsBareKeyword(nameEnd) ? SetOptionPart.None : SetOptionPart.Name;
    }

    /// <summary>SET 選項的名稱或值寫得出這個詞元：名稱、數值（含正負號）、字串、變數、點號與逗號。</summary>
    private static bool CanBelongToSetOption(SqlToken token)
    {
        return token.Kind switch
        {
            SqlTokenKind.Identifier or SqlTokenKind.Number or SqlTokenKind.String or SqlTokenKind.Variable => true,
            SqlTokenKind.Punctuation => token.Value is "." or ",",
            SqlTokenKind.Operator => token.Value is "-" or "+",
            _ => false
        };
    }

    /// <summary>
    /// <paramref name="setIndex"/> 的 <c>SET</c> 帶出的是選項，而不是 UPDATE 的資料行指派。
    /// </summary>
    /// <remarks>
    /// SET 前一格是明確的語句界線（開頭、BEGIN、模組主體的 AS、IF 的條件）時是選項：
    /// <c>ALTER PROCEDURE p AS SET</c> 與觸發程序的 <c>AFTER UPDATE AS SET</c> 都是一句的開始。
    /// 其餘看它接在哪一個動詞後面（<see cref="FindVerb"/>）：UPDATE 就是資料行指派
    /// （<c>UPDATE t⏎SET</c>、MERGE 的 <c>THEN UPDATE SET</c>）；別的動詞或沒有就是選項——
    /// <c>UPDATE t SET a = 1 SET NOCOUNT</c> 先碰到的是前一個 SET，後面那個 SET 因此是新的一句。
    /// 換行補上的語句開頭不算：<c>UPDATE t⏎SET</c> 最常見。
    ///
    /// <c>ALTER DATABASE x SET ANSI_NULLS ON</c> 的 SET 也是選項：名稱與值的形狀與 SET 敘述相同，
    /// 值寫完同樣結束這一句。
    /// </remarks>
    private bool IntroducesOptions(int setIndex)
    {
        var before = KeywordsBefore(setIndex);

        if (before != SqlKeywordPosition.Any && (before & StatementBoundaries) != SqlKeywordPosition.None)
        {
            return true;
        }

        var verb = FindVerb(setIndex - 1);

        return verb < 0 || !tokens[verb].IsKeyword("UPDATE");
    }

    /// <summary>
    /// <paramref name="asIndex"/> 的 <c>AS</c> 後面接的是別名，而不是別的東西。
    /// </summary>
    /// <param name="afterAlias">別名寫完之後的位置。</param>
    /// <remarks>
    /// <c>AS</c> 在 T-SQL 裡接兩種完全不同的東西，而分辨它們的線索不在後面
    /// （後面還沒打出來）而在前面：
    ///
    /// <list type="bullet">
    /// <item>一個運算式或一個資料來源剛寫完 → 後面是<b>別名</b>：
    /// <c>SELECT x AS </c>、<c>FROM t AS </c>、<c>FROM (SELECT …) AS </c>。</item>
    /// <item>其餘 → 後面不是名字，清單照常：<c>CREATE PROCEDURE p AS </c> 之後
    /// 是主體（見 <see cref="OpensModuleBody"/>），<c>CAST(x AS </c> 之後是型別，
    /// <c>EXECUTE AS </c> 之後是 USER。</item>
    /// </list>
    ///
    /// 所以問的是同一個問題：<c>AS</c> 前面是不是一項剛寫完、還沒有別名的清單項目——
    /// 與同一行沒有 AS 的別名是同一條規則（<see cref="IsUnaliasedItem"/>）。只看位置是
    /// 資料來源尾端不夠：<c>FROM t FOR SYSTEM_TIME AS </c> 也在那個位置，後面接的卻是
    /// <c>OF</c>。前面那一格本來就寫得出名字時（衍生資料表的別名是文法強制的）也是別名，
    /// 多一個 <c>AS</c> 不改變這件事。
    ///
    /// 比的是<b>整個值相等</b>而不是位元交集：判不出位置時回傳的
    /// <see cref="SqlKeywordPosition.Any"/> 含著上面那兩個旗標，用交集的話
    /// <c>CREATE PROCEDURE p AS </c> 也會被當成別名，主體開頭的 BEGIN、SELECT
    /// 就整組消失——這裡的 fail-open 必須真的 open。
    /// </remarks>
    private bool IntroducesAlias(
        int asIndex,
        out SqlKeywordPosition afterAlias)
    {
        var before = AnalyzeAt(asIndex - 1, followAlias: false);
        afterAlias = before.Keywords;

        return before.Slot is SqlCompletionSlot.Name or SqlCompletionSlot.MaybeName
            || IsUnaliasedItem(asIndex - 1, before.Keywords);
    }

    /// <summary>
    /// 游標剛好在一整組括號之後。
    /// </summary>
    /// <remarks>
    /// 括號是什麼由它前面那個字決定，而不是由裡面的內容決定：
    /// <c>FROM (SELECT …)</c> 是衍生資料表，<c>WHERE x IN (SELECT …)</c>
    /// 是運算式，兩者裡面裝的是同一個東西。
    ///
    /// 文法強制別名的括號之後那一格是別名或它前面的 <c>AS</c>：衍生資料表
    /// （<c>FROM (SELECT 1)</c> 直接是語法錯誤，含 APPLY 與 MERGE 的 USING）與 <c>PIVOT (…)</c>、
    /// <c>UNPIVOT (…)</c>。與 <c>FROM dbo.T </c> 同一種可能是名字的格子：列得出 AS，軟選讓 Enter 保住別名。
    /// 判成一定是名字的話清單整個不開，<c>AS</c> 打不出來。別名是必填的，換行也不改變這件事。
    /// 其餘情形這一整組括號只是一個算完的運算元，跳過它，位置由更前面的子句關鍵字決定。
    /// </remarks>
    private SqlCaretPosition AfterGroup(int close)
    {
        var open = SqlTokenNavigator.FindOpeningParenthesis(tokens, close);

        if (open < 0)
        {
            // 括號配不起來，前面的文字說明不了這裡是什麼位置。
            return new SqlCaretPosition(SqlKeywordPosition.Any);
        }

        if (RequiresAlias(open))
        {
            return new SqlCaretPosition(SqlKeywordPosition.TableSourceTail, SqlCompletionSlot.MaybeName);
        }

        // WINDOW 子句的一項寫完：逗號或查詢之後的子句，不借 WINDOW 前面那個子句的尾端。
        if (SqlWindowClause.OpensDefinition(tokens, open))
        {
            return new SqlCaretPosition(SqlKeywordPosition.WindowClauseTail);
        }

        // CTE 寫完之後是它自己那一句的開頭：SELECT、INSERT、UPDATE、DELETE、MERGE。
        if (EndsCommonTableExpression(close))
        {
            return new SqlCaretPosition(SqlKeywordPosition.StatementStart);
        }

        // 敘述自己的格子也以一整組括號寫完：MERGE 的 VALUES (…)、GRANT SELECT (a, b)。
        if (FindStatementSlot(close) is { } slot)
        {
            return new SqlCaretPosition(slot);
        }

        // STRING_AGG(…) WITHIN GROUP (ORDER BY …) 與前面那次呼叫是一個單位，之後照那次呼叫：還接得了 OVER。
        // 不跳過的話 GROUP 會被當成 GROUP BY 的錨點。
        if (EndsWithinGroup(open))
        {
            return AfterGroup(open - 3);
        }

        return new SqlCaretPosition(FindClausePosition(CallsUpdateFunction(open) ? open - 2 : open - 1));
    }

    /// <summary><paramref name="open"/> 是 <c>UPDATE(a)</c> 這個函式的括號。</summary>
    /// <remarks>
    /// 與 <see cref="FindVerb"/> 同一條：緊接括號的 UPDATE 是觸發程序的函式，與括號同一個運算元；當成 DML 的錨點的話
    /// <c>IF (UPDATE(a) </c> 之後是資料來源尾端，列不出 OR。其餘錨點（<c>WHERE (</c>、<c>FROM (</c>）接括號仍是錨點，所以只認 UPDATE。
    /// </remarks>
    private bool CallsUpdateFunction(int open) =>
        open >= 1 && IsBareKeyword(open - 1) && tokens[open - 1].IsKeyword("UPDATE");

    /// <summary><paramref name="open"/> 開的是 <c>STRING_AGG(…) WITHIN GROUP (</c> 的那一組括號。</summary>
    private bool EndsWithinGroup(int open) =>
        open >= 3 && tokens[open - 1].IsKeyword("GROUP") && tokens[open - 2].IsKeyword("WITHIN") &&
        tokens[open - 3].IsPunctuation(")");

    /// <summary>
    /// 寫得出運算式的子句尾端：一個運算元寫完時疊上 <see cref="SqlKeywordPosition.OperandTail"/>。
    /// </summary>
    /// <remarks>
    /// 資料來源、INTO 的新資料表、索引鍵這些尾端也是寫完一個名稱，那裡的名稱不是運算元，不接 AT。
    /// </remarks>
    private const SqlKeywordPosition ExpressionClauseTails =
        SqlKeywordPosition.SelectListTail |
        SqlKeywordPosition.ExpressionTail |
        SqlKeywordPosition.OrderByTail |
        SqlKeywordPosition.GroupByTail |
        SqlKeywordPosition.UpdateSetTail |
        SqlKeywordPosition.CaseArm |
        SqlKeywordPosition.CaseBody |
        SqlKeywordPosition.WindowOrderTail;

    /// <summary>
    /// <paramref name="last"/> 寫完運算式裡的一個運算元時，在 <paramref name="position"/> 上疊加運算元之後的位置：
    /// 任何運算元之後都接 <c>COLLATE</c>、<c>AT TIME ZONE</c>，函式呼叫之後另接 <c>OVER</c>。
    /// </summary>
    /// <remarks>
    /// 運算元在哪個子句裡都一樣：寫在 WHERE、選取清單、資料行的預設值還是計算運算式，後綴都是同一組。
    /// 各子句各認一份的症狀是選取清單列得出 AT、WHERE 與 DEFAULT 之後列不出來。
    /// 資料行定義的尾端只在預設值與計算運算式之後疊加：型別之後（<c>a int |</c>）不是運算元。
    ///
    /// OVER 只在選取清單與 ORDER BY 的尾端，視窗函式只寫得在那裡。
    /// </remarks>
    private SqlKeywordPosition AddOperandTail(SqlKeywordPosition position, int last)
    {
        if (position == SqlKeywordPosition.Any || !SqlOperand.Ends(tokens, last))
        {
            return position;
        }

        if ((position & ExpressionClauseTails) != SqlKeywordPosition.None)
        {
            position |= SqlKeywordPosition.OperandTail;

            return (position & (SqlKeywordPosition.SelectListTail | SqlKeywordPosition.OrderByTail)) != SqlKeywordPosition.None &&
                EndsFunctionCall(last)
                    ? position | SqlKeywordPosition.FunctionCallTail
                    : position;
        }

        return position == SqlKeywordPosition.ColumnDefinitionTail && EndsColumnExpression(last)
            ? position | SqlKeywordPosition.OperandTail
            : position;
    }

    /// <summary>
    /// <paramref name="last"/> 寫完一次接得了 OVER 的呼叫：內建函式的括號，或 <c>NEXT VALUE FOR</c> 的序列名稱。
    /// </summary>
    /// <remarks>
    /// 限定的名稱（<c>dbo.fn_Agg(a)</c>）也算：CLR 使用者定義彙總一定寫結構描述，接得了 OVER，
    /// 只看文字分不出它與純量函式。<c>STRING_AGG(…) WITHIN GROUP (…)</c> 與前面那次呼叫是一個單位，照那次呼叫算。
    /// </remarks>
    private bool EndsFunctionCall(int last)
    {
        if (tokens[last].IsPunctuation(")"))
        {
            var open = SqlTokenNavigator.FindOpeningParenthesis(tokens, last);

            if (open >= 0 && EndsWithinGroup(open))
            {
                return EndsFunctionCall(open - 3);
            }

            return open >= 1 && IsPlainWord(open - 1);
        }

        var name = tokens[last].Kind == SqlTokenKind.Identifier ? SqlTokenNavigator.SkipQualifiedNameBackward(tokens, last) : -1;

        return name >= 3 &&
            tokens[name - 1].IsKeyword("FOR") &&
            tokens[name - 2].IsKeyword("VALUE") &&
            tokens[name - 3].IsKeyword("NEXT");
    }

    /// <summary><paramref name="open"/> 開啟的那一組括號之後，文法強制要寫別名。</summary>
    private bool RequiresAlias(int open)
    {
        if (open < 1 || !IsBareKeyword(open - 1))
        {
            return false;
        }

        var before = tokens[open - 1];

        return before.IsKeyword("PIVOT") ||
            before.IsKeyword("UNPIVOT") ||
            (TableSourceKeywords.Contains(before.Value) && SqlTokenNavigator.OpensQuery(tokens, open));
    }

    /// <summary>往回找最近的子句關鍵字，取它的「子句尾端」位置。</summary>
    private SqlKeywordPosition FindClausePosition(int from)
    {
        return FindAnchorPosition(from, ClauseAnchors);
    }

    /// <summary>
    /// 往回找最近的子句關鍵字，並以 <paramref name="anchors"/> 換成位置。
    /// </summary>
    /// <param name="anchors">
    /// ORDER BY／GROUP BY 的錨點是 <c>BY</c>，以兩個字的鍵查：子句尾端分得出兩者
    /// （ASC／DESC 與 HAVING 各屬一邊），清單起點兩者都是欄位本身。
    /// </param>
    /// <remarks>
    /// 途中遇到右括號一律跳到配對的左括號之前：那一整組是一個運算元，
    /// 裡面的子句屬於它自己。配不起來的左括號（使用者才剛打開、還沒關上的那個）
    /// 則照樣穿過去——<c>SELECT COUNT(a </c> 的位置仍然由外層的 SELECT 決定。清單的下一項例外：
    /// 那個左括號就是清單的起點，見 <see cref="ListAnchors"/> 那一條。
    ///
    /// 跳過的括號兩兩不重疊，所以整趟仍然是線性的，不會因為括號多就退化。
    ///
    /// <c>CASE … END</c> 是同一件事的第二次：寫完的那一組整組跳過。還沒寫完的 CASE
    /// 則是游標所在的那一層——<c>SELECT CASE WHEN a = 1 THEN b </c> 之後接的是
    /// WHEN、ELSE、END，不是 FROM。位置由往回遇到的第一個 WHEN／THEN／ELSE 決定。
    /// WHEN 的條件不借用述詞尾端：那會帶進 WHERE、GROUP、UNION 這些 CASE 裡寫不出的
    /// 子句字；IN、LIKE、THEN、AND 由產生器的樣板直接分到 CaseArm。
    /// 穿過沒關上的左括號之後就不再認：那時游標在括號裡的另一個運算式，
    /// 外層 CASE 走到哪一段與它無關，照舊由子句錨點決定。述詞位置上的括號例外（<see cref="GroupsPredicates"/>）：
    /// <c>WHEN a = 1 AND (b = 2 OR c </c> 還在同一個條件裡，接 IS、THEN。
    ///
    /// <c>IIF(</c> 的第一個引數是述詞，那個左括號就是它的 WHERE；逗號之後的引數是一般的值。
    ///
    /// 錨點只在游標所在的這一句裡找：分號、GO 與這一句的開頭（<see cref="IsStatementHead"/>）
    /// 之前是別的敘述。走到那裡還沒有錨點，就是這一句自己沒有子句關鍵字（<c>EXEC</c>、
    /// <c>PRINT</c>、<c>RETURN</c>），判不出來，不借上一句的——<c>WHERE b = 1⏎EXEC p @x </c>
    /// 借到 WHERE 的話 OUTPUT 就不見了。
    ///
    /// <c>IF</c>、<c>WHILE</c> 的錨點帶著語句開頭，只有它們自己是一句的開頭時才算
    /// （<c>DROP TABLE IF EXISTS</c> 的 IF 不是）；穿過沒關上的左括號（<c>IF (@a = 1 </c>）
    /// 時還在條件裡面，拿掉語句開頭。
    /// </remarks>
    private SqlKeywordPosition FindAnchorPosition(
        int from,
        Dictionary<string, SqlKeywordPosition> anchors)
    {
        SqlKeywordPosition? caseArm = null;
        var insideGroup = false;

        // 穿過的括號裡有一組不是述詞（函式引數、IN 的值）：游標在另一個運算式裡，外層 CASE 走到哪一段與它無關。
        var insideOperand = false;

        // 清單的下一項是從逗號之後問起的：游標不在那個括號的第一項裡。
        var pastComma = anchors == ListAnchors;

        for (var index = from; index >= 0; index--)
        {
            var token = tokens[index];

            if (token.IsPunctuation(")"))
            {
                var open = SqlTokenNavigator.FindOpeningParenthesis(tokens, index);

                if (open < 0)
                {
                    return SqlKeywordPosition.Any;
                }

                index = CallsUpdateFunction(open) ? open - 1 : open;
                continue;
            }

            if (token.IsPunctuation(";") || token.IsKeyword("GO"))
            {
                return SqlKeywordPosition.Any;
            }

            if (token.Kind != SqlTokenKind.Identifier || token.IsQuoted)
            {
                // IIF 的第一個引數是述詞，左括號就是它的 WHERE：IIF(Fee > 2 之後接 AND、OR，IIF(@a 之後接 IS。
                // 穿出去借外層的話只剩選取清單尾端。逗號之後是一般的值，照常。
                if (token.IsPunctuation("(") && !pastComma && index >= 1 && tokens[index - 1].IsKeyword("IIF"))
                {
                    return anchors["WHERE"];
                }

                pastComma = token.IsPunctuation(",") || (pastComma && !token.IsPunctuation("("));

                // 資料行定義清單的逗號之前是上一項：CONNECTION (a TO b) ON DELETE CASCADE, CONSTRAINT x 借到上一項的 ON
                // 會被當成聯結條件，這一項的位置判不出來。
                if (token.IsPunctuation(",") && OpensColumnDefinitions(FindUnclosedParenthesis(index - 1)))
                {
                    return SqlKeywordPosition.Any;
                }

                // 清單的下一項回到清單的起點，而沒關上的左括號本身就是一份清單的起點（引數、
                // VALUES 的一列、IN 的值）：穿出去借外層子句的清單，VALUES (1, 會拿到 INTO 的資料來源、
                // SET @a = IIF(x, 會拿到指派目標，兩邊都列不出 NULL。
                if (anchors == ListAnchors && token.IsPunctuation("("))
                {
                    return KeywordsAfter(index);
                }

                // 視窗規格的括號自己就是一個子句：OVER (w |、OVER (PARTITION BY a | 之後還接 ORDER 與框架，
                // 不穿出去借選取清單的尾端。
                if (!insideGroup && token.IsPunctuation("(") && SqlWindowClause.OpensSpecification(tokens, index))
                {
                    return SqlKeywordPosition.WindowSpecification;
                }

                insideGroup |= token.IsPunctuation("(");
                insideOperand |= token.IsPunctuation("(") && !GroupsPredicates(index);
                continue;
            }

            if (token.IsKeyword("END") && FindCaseStart(index) is var caseStart and >= 0)
            {
                index = caseStart;
                continue;
            }

            if (!insideOperand)
            {
                if (caseArm is null && token.IsKeyword("WHEN"))
                {
                    caseArm = SqlKeywordPosition.CaseArm;
                }
                else if (caseArm is null && (token.IsKeyword("THEN") || token.IsKeyword("ELSE")))
                {
                    caseArm = SqlKeywordPosition.CaseBody;
                }

                // 簡單 CASE 的 CASE a 之後還沒有任何一段，接的是 WHEN。
                if (token.IsKeyword("CASE"))
                {
                    return caseArm ?? SqlKeywordPosition.CaseBody;
                }
            }

            if (IsOrderOrGroupBy(index))
            {
                // 視窗規格裡 ORDER BY 的排序項之後接框架，不接查詢的 OFFSET、UNION；PARTITION BY 的一項寫完
                // 回到視窗規格。逗號之後兩者都與 GROUP BY 一樣是下一個欄位。
                if (anchors == ClauseAnchors && !insideGroup && InWindowSpecification(index - 1))
                {
                    return tokens[index - 1].IsKeyword("ORDER")
                        ? SqlKeywordPosition.WindowOrderTail
                        : SqlKeywordPosition.WindowSpecification;
                }

                return anchors[tokens[index - 1].IsKeyword("ORDER") ? OrderBy : GroupBy];
            }

            if (IsDmlOutput(index))
            {
                var output = anchors == ClauseAnchors
                    ? SqlKeywordPosition.SelectListTail | FindClausePosition(index - 1)
                    : SqlKeywordPosition.SelectList;
                return insideGroup ? output & ~SqlKeywordPosition.StatementStart : output;
            }

            if (OpensReceiveList(index))
            {
                return anchors == ClauseAnchors ? SqlKeywordPosition.SelectListTail : SqlKeywordPosition.SelectList;
            }

            if (ComparesDistinct(index))
            {
                continue;
            }

            if (anchors.TryGetValue(token.Value, out var position) && !NamesBlockOperation(index) &&
                ((position & SqlKeywordPosition.StatementStart) == SqlKeywordPosition.None || IsStatementHead(index)))
            {
                if (RefineAnchor(index, clauseEnd: anchors == ClauseAnchors) is { } refined)
                {
                    if (refined == SqlKeywordPosition.Any)
                    {
                        return refined;
                    }

                    position = refined;
                }

                return insideGroup ? position & ~SqlKeywordPosition.StatementStart : position;
            }

            if (IsStatementHead(index))
            {
                return SqlKeywordPosition.Any;
            }
        }

        return SqlKeywordPosition.Any;
    }

    /// <summary>
    /// <paramref name="open"/> 的左括號在述詞的位置上（<c>AND (</c>、<c>WHEN (</c>、<c>NOT (</c>）：
    /// 括號裡是一組述詞，不是另一個運算式。
    /// </summary>
    private bool GroupsPredicates(int open)
    {
        return open >= 1 &&
            tokens[open - 1].Kind == SqlTokenKind.Identifier &&
            !tokens[open - 1].IsQuoted &&
            AfterKeyword.TryGetValue(tokens[open - 1].Value, out var position) &&
            (position & SqlKeywordPosition.Predicate) != SqlKeywordPosition.None;
    }

    /// <summary>
    /// 同一個子句錨點屬於不同敘述時，子句寫完之後接的字不同：<c>SELECT … INTO #t </c> 接 FROM，
    /// <c>INSERT INTO t </c> 不接；<c>FETCH NEXT FROM c </c> 接 INTO，查詢的 FROM 不接。
    /// </summary>
    /// <param name="clauseEnd">問的是子句尾端（<see cref="ClauseAnchors"/>），不是清單的起點。</param>
    /// <remarks>
    /// 不接資料來源的 FROM、INTO（<see cref="IntroducesDataSource"/>）不是資料來源清單：尾端與逗號之後
    /// 都判不出位置，<c>RESTORE … FROM DISK = 'a', </c>、<c>FETCH c INTO @a, </c> 不能列出資料表。
    /// </remarks>
    private SqlKeywordPosition? RefineAnchor(int anchor, bool clauseEnd)
    {
        var token = tokens[anchor];

        if ((token.IsKeyword("FROM") || token.IsKeyword("INTO")) && !IntroducesDataSource(anchor))
        {
            return clauseEnd && IntroducesCursor(anchor) ? SqlKeywordPosition.FetchTail : SqlKeywordPosition.Any;
        }

        if (clauseEnd && token.IsKeyword("INTO") && IsSelectInto(anchor))
        {
            return SqlKeywordPosition.SelectIntoTail;
        }

        // OUTPUT … INTO @t 寫完之後回到那句 DML：UPDATE 還接得了 FROM、WHERE。
        if (clauseEnd && token.IsKeyword("INTO") && FindDmlOutput(anchor - 1) is var output and >= 0)
        {
            return SqlKeywordPosition.TableSourceTail | FindClausePosition(output - 1);
        }

        return null;
    }

    /// <summary><paramref name="index"/> 在視窗規格（<c>OVER (</c>、<c>WINDOW w AS (</c>）的括號裡。</summary>
    private bool InWindowSpecification(int index) =>
        SqlWindowClause.OpensSpecification(tokens, FindUnclosedParenthesis(index - 1));

    /// <summary><paramref name="index"/> 是不是 ORDER BY、GROUP BY 或視窗 PARTITION BY 的那個 BY：之後是一份欄位清單。</summary>
    private bool IsOrderOrGroupBy(int index)
    {
        if (index < 1 || !tokens[index].IsKeyword("BY"))
        {
            return false;
        }

        var previous = tokens[index - 1];
        return previous.IsKeyword("ORDER") || previous.IsKeyword("GROUP") || previous.IsKeyword("PARTITION");
    }
}
