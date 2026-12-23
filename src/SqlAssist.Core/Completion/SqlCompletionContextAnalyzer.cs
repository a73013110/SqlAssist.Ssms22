using System;
using System.Collections.Generic;
using System.Linq;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Parsing;

namespace SqlAssist.Core.Completion;

public static class SqlCompletionContextAnalyzer
{
    /// <summary>
    /// 分析游標前方的文字。
    /// </summary>
    /// <remarks>
    /// 只看游標之前的文字，因此無法解析別名：<c>SELECT u.| FROM Lib_Reader u</c>
    /// 的 FROM 子句在游標後方。需要欄位建議時請改用帶完整文字的多載。
    /// </remarks>
    public static SqlCompletionContext Analyze(string textBeforeCaret)
    {
        if (textBeforeCaret is null)
        {
            throw new ArgumentNullException(nameof(textBeforeCaret));
        }

        return Analyze(new SqlScriptTokens(textBeforeCaret), textBeforeCaret);
    }

    private static SqlCompletionContext Analyze(SqlScriptTokens script, string textBeforeCaret)
    {
        var tokenStart = FindTokenStart(textBeforeCaret);

        if (SqlLexicalContext.IsCode(textBeforeCaret, tokenStart))
        {
            // 片語之後的片段要把開頭的字接上原文再問一次（SuggestionContextFilter），只有那時用得到原文。
            var context = AnalyzeToken(script, textBeforeCaret, tokenStart);

            return context.ClausePhrase is null ? context : context.WithTextBeforeCaret(textBeforeCaret);
        }

        // 字串與註解裡什麼都不補；方括號裡是例外——那裡放的是名稱，左方括號本身就是
        // 名稱的第一個字元。從左方括號起算照一般的名稱分析，前方的位置、限定字與
        // 目標都與沒打方括號時相同，差別只在清單與提交（見 SqlCompletionContext.Bracketed）。
        var bracket = SqlIdentifier.FindOpenBracket(textBeforeCaret);

        return bracket < 0
            ? Inert(tokenStart)
            : AnalyzeToken(script, textBeforeCaret, bracket).AsBracketed();
    }

    private static SqlCompletionContext AnalyzeToken(SqlScriptTokens script, string textBeforeCaret, int tokenStart)
    {
        var prefix = SqlIdentifier.UnquoteOpening(textBeforeCaret.Substring(tokenStart));

        // 小老鼠開頭的詞元不必看位置，也不必看前導關鍵字：它要的東西只有兩種，
        // 而兩種都與周圍的文法無關。方括號裡的也是：[@rows] 是資料表變數當限定字的寫法
        // （SqlInsertionText.QuoteQualifier），清單只留得下包得起來的那幾個（SuggestionContextFilter）。
        if (prefix.Length > 0 && prefix[0] == '@')
        {
            return AnalyzeVariable(script, textBeforeCaret, tokenStart, prefix);
        }

        // 詞法分析只做一次：位置與「這裡是不是型別的位置」問的是同一段文字，
        // 各自再分析一次的話，每按一鍵就把游標前的整份指令碼掃兩遍。
        var textBeforeToken = textBeforeCaret.Substring(0, tokenStart);
        var tokens = script.Before(tokenStart);
        var beforeToken = CodeBefore(textBeforeToken, tokens);

        // 數值常值裡沒有東西可補：T-SQL 的一般識別字不能以數字開頭，
        // 所以清單裡沒有一項會是對的。位置分析在這裡也幫不上忙——運算子之後
        // 一律是 Any，於是 SET Quantity = Quantity - 10 打到 10 的時候整個目錄
        // 進場，模糊比對撈回 LOG10，而使用者順手按下 Enter 就把數字換成了
        // 一個函式名稱。
        if (IsInNumericLiteral(textBeforeCaret, tokenStart, beforeToken))
        {
            return Inert(tokenStart);
        }

        // 限定字之後（dbo.| 或 u.|）要的是名稱，關鍵字在那裡一個都不該出現，
        // 但這裡不用特別處理：限定字會讓 Target 收斂，關鍵字已經被目標過濾擋掉。
        if (QualifiesScalarVariable(beforeToken, tokens))
        {
            return Inert(tokenStart);
        }

        var caret = SqlKeywordPositionAnalyzer.Analyze(tokens, textBeforeToken);
        var keywordPosition = caret.Keywords;
        var qualifierPath = ExtractQualifierPath(
            beforeToken,
            out var beforeQualifier,
            out var qualifierStart);

        // 視窗名稱那一格：OVER 之後與視窗規格的左括號之後（基底視窗）。排在封閉片語之前：
        // 括號之後的 PARTITION、ORDER 由封閉的片語給，指令碼取的視窗名稱也要列。
        if (qualifierPath is null && SqlWindowClause.IntroducesReference(tokens, tokens.Count - 1))
        {
            return new SqlCompletionContext(
                SqlCompletionSlot.Grammar,
                tokenStart,
                prefix,
                CompletionTarget.Window,
                keywordPosition: keywordPosition,
                clausePhrase: caret.Phrase);
        }

        // 目錄物件的名稱格（ALTER LOGIN 、DEFAULT_SCHEMA = 、GRANT … TO ）排在封閉片語之前：擁有者那一格
        // （CREATE CERTIFICATE c AUTHORIZATION ）的片語寫不完整句，照封閉判的話一個字都不列。片語的字照樣帶著。
        if (qualifierPath is null && SqlCatalogEntityPosition.Resolve(tokens, textBeforeToken, caret) is { } entitySlot)
        {
            return new SqlCompletionContext(
                SqlCompletionSlot.Grammar,
                tokenStart,
                prefix,
                CompletionTarget.CatalogEntity,
                keywordPosition: entitySlot.Keywords,
                clausePhrase: entitySlot.Phrase is { Phrase.IsAdditive: false } ? entitySlot.Phrase : null,
                catalogEntities: entitySlot.Entities);
        }

        // 封閉的子句片語排在其他封閉清單之前：片語比對的是游標前的整條尾巴，
        // CREATE INDEX … WITH ( 是索引選項，只看「WITH 緊接著左括號」會當成資料表提示。
        // 名字那一格也在它之後問：片語說得出這裡要什麼，就不是使用者要取的名字。
        // 型別可以不寫的那一格（CREATE TABLE t (timestamp |）例外：資料行定義尾端的片語封閉，型別仍接得上。
        var typeIsOptional = keywordPosition != SqlKeywordPosition.Any &&
            (keywordPosition & SqlKeywordPosition.ColumnDefinitionTail) != SqlKeywordPosition.None &&
            SqlDataTypePosition.IsDataTypeSlot(tokens, textBeforeToken);

        if (caret.Phrase is { IsClosed: true } closedPhrase && !typeIsOptional)
        {
            return new SqlCompletionContext(
                SqlCompletionSlot.Grammar,
                tokenStart,
                prefix,
                CompletionTarget.ClauseKeyword,
                keywordPosition: keywordPosition,
                clausePhrase: closedPhrase);
        }

        // 引數與提示的封閉清單同樣排在「這裡不接受任何關鍵字」之前：
        // 那幾個位置除了清單上的字沒有別的東西是對的。片語只比對到可能時一併帶著：
        // USE d⏎ALTER TABLE t REBUILD WITH ( 的前一格判不出位置，WITH ( 也可能是重建選項。
        // 附加片語不帶：它只補目錄的關鍵字，這一格本來就不收關鍵字。
        if (SqlArgumentPosition.TryResolve(tokens, out var argumentTarget))
        {
            return new SqlCompletionContext(
                SqlCompletionSlot.Grammar,
                tokenStart,
                prefix,
                argumentTarget,
                clausePhrase: caret.Phrase is { Phrase.IsAdditive: false } ? caret.Phrase : null);
        }

        // 名單只有伺服器知道的那幾種（定序、語言、時區）同理；片語認得出 SET LANGUAGE 與
        // AT TIME ZONE，但剖析器在那一格什麼名稱都收，片語給不出字，也就不封閉。
        // 片語照樣帶著：它說得出這一格收不收變數（AT TIME ZONE @tz），清單空前綴就開，變數要在那時放進去。
        if (SqlInstanceList.TryResolve(textBeforeToken, tokens, out var instanceList))
        {
            return new SqlCompletionContext(
                SqlCompletionSlot.Grammar,
                tokenStart,
                prefix,
                instanceList.Target,
                clausePhrase: caret.Phrase is { Phrase.IsAdditive: false } ? caret.Phrase : null);
        }

        // 型別的位置要排在「這裡不接受任何關鍵字」之前問：CAST(x AS | 在位置分析
        // 眼中與 SELECT x AS | 的別名一模一樣，會被那一條整份收掉。
        //
        // 限定字要帶著走：DECLARE @t dbo.| 只該列出 dbo 的自訂型別，
        // 而內建型別沒有結構描述，會被結構描述過濾自己擋掉——dbo.INT 不是東西。
        // 片語也帶著：資料行定義裡的 PERIOD 在剖析器眼中也是資料行名稱，之後的 FOR 由片語給。
        if (SqlDataTypePosition.IsDataTypeSlot(tokens, textBeforeToken))
        {
            return new SqlCompletionContext(
                SqlCompletionSlot.Grammar,
                tokenStart,
                prefix,
                CompletionTarget.DataType,
                qualifierPath,
                qualifierStart: qualifierStart,
                clausePhrase: caret.Phrase,
                acceptsTypeAs: SqlDataTypePosition.AcceptsAs(tokens, textBeforeToken),
                typeIsOptional: typeIsOptional);
        }

        // 這個位置文法上只能是使用者自己取的名字：AS 之後的別名、
        // CREATE 的物件名稱、CTE 名稱、SELECT … INTO 的新資料表。底下的目標判斷都在問
        // 「要列哪一類既有物件」，對新名字沒有意義——CREATE PROCEDURE dbo. 的限定字
        // 也一起丟掉，那裡沒有要查的東西。可能是名字的那一格照常往下走：清單以軟選開啟，
        // 列什麼仍由位置決定。
        if (caret.Slot == SqlCompletionSlot.Name)
        {
            // 與 CREATE 的名稱格同一條規則：片語列得出字就是可能是名字（一句開頭的 WITH 也接 XMLNAMESPACES）。
            // 既有物件沒有一個是對的，清單只有片語的字；打了字才開、軟選，Enter 保住新取的名字。
            if (caret.Phrase is { IsCertain: true } namePhrase && namePhrase.Phrase.Words.Count > 0)
            {
                return new SqlCompletionContext(
                    SqlCompletionSlot.MaybeName,
                    tokenStart,
                    prefix,
                    CompletionTarget.ClauseKeyword,
                    keywordPosition: keywordPosition,
                    clausePhrase: namePhrase);
            }

            return new SqlCompletionContext(
                SqlCompletionSlot.Name,
                tokenStart,
                prefix,
                CompletionTarget.Any,
                keywordPosition: keywordPosition);
        }

        // CREATE PROCEDURE | 的第一段可能是結構描述：名字是新的，限定它的結構描述不是。
        // 物件與關鍵字都不對，底下的目標判斷不必問。
        if (caret.NewNameQualifier)
        {
            return new SqlCompletionContext(
                caret.Slot,
                tokenStart,
                prefix,
                CompletionTarget.Schema,
                keywordPosition: keywordPosition);
        }

        // CREATE INDEX ix ON | 的 ON 後面是資料表，JOIN b ON | 的 ON 後面是述詞。
        // 這一條先問，因為它是唯一需要看詞元的：DetermineTarget 只認得游標前一、
        // 兩個詞元的字面值，而分辨這兩種 ON 要再往前看一個名稱單位。
        // 判斷本身與範圍分析共用 SqlDdlTarget——分岔的症狀是清單列得出資料表、
        // 欄位卻一個都沒有。
        var ddlOn = SqlDdlTarget.FindTrailingDataSourceOn(tokens);

        if (ddlOn >= 0)
        {
            return new SqlCompletionContext(
                caret.Slot,
                tokenStart,
                prefix,
                CompletionTarget.DataSource,
                qualifierPath,
                tokens[ddlOn].Start,
                CompletionIntent.Reference,
                columnSources: null,
                keywordPosition,
                qualifierStart: qualifierStart,
                clausePhrase: caret.Phrase);
        }

        // 目標問的是「要哪一類名稱」；位置說這一格寫不出任何名稱時問題不成立。只看前一兩個字面值的
        // DetermineTarget 會把 AFTER INSERT, UPDATE 的 UPDATE 當成動詞，把整份關鍵字擋掉。
        var targetKeywordStart = -1;
        var intent = CompletionIntent.Reference;
        var target = keywordPosition.AcceptsNames()
            ? DetermineTarget(
                qualifierPath is null ? beforeToken : beforeQualifier,
                tokens,
                textBeforeToken,
                ObjectNameSlot(tokens, textBeforeToken, caret, qualifierPath is null ? -1 : qualifierStart),
                out targetKeywordStart,
                out intent)
            : CompletionTarget.Any;

        // FROM a, | 與 FROM a, LibArchive.| 都還在同一個資料來源清單裡，而
        // DetermineTarget 只認得游標前一、兩個詞元的字面值——那裡只有一個逗號。
        // 位置分析早就回答過同一個問題（逗號回到清單的起點），這裡用它的答案，
        // 不再自己回頭找一次 FROM。
        //
        // 少了這一條，逗號之後的目標是 Any 而前綴是空的，來源根本不參與，
        // 使用者要多打一個字才有清單，而那一份還缺了只存在於指令碼裡的暫存
        // 資料表與 CTE；限定字那一支更糟——它會被當成別名，列出一張不存在的
        // 資料表的欄位，看起來就是「這裡永遠沒有建議」。
        if (target == CompletionTarget.Any && ContinuesDataSourceList(tokens, keywordPosition))
        {
            target = CompletionTarget.DataSource;
        }

        // UPDATE t SET |、INSERT INTO t (| 要的是 t 的資料行：那是省略掉的限定字，
        // 與 t.| 一樣只記下寫了什麼，別名要到看得見游標後方的全文分析才解得開。
        var columnOwner = target == CompletionTarget.Any && qualifierPath is null
            ? SqlColumnOwner.Find(tokens, keywordPosition)
            : null;

        return new SqlCompletionContext(
            caret.Slot,
            tokenStart,
            prefix,
            target,
            qualifierPath,
            targetKeywordStart,
            intent,
            columnSources: null,
            keywordPosition,
            qualifierStart: qualifierStart,
            clausePhrase: caret.Phrase,
            startsBatch: caret.StartsBatch,
            columnOwner: columnOwner,
            acceptsTypeAs: SqlDataTypePosition.AcceptsAs(tokens, textBeforeToken));
    }

    /// <summary>
    /// 分析整份文字中游標所在的位置，補上敘述看得到的欄位來源，
    /// 並在限定字指向敘述內的資料來源時把建議目標改成欄位。
    /// </summary>
    /// <remarks>
    /// 必須看得到游標後方的文字：<c>SELECT u.| FROM dbo.Lib_Reader u</c> 這種
    /// 編輯既有查詢的情形，FROM 子句在游標之後，只看前文永遠解析不出 <c>u</c>。
    ///
    /// 一次詞法分析算完兩件事：呼叫端只要拿 <see cref="SqlCompletionContext.ScopeSources"/>，
    /// 不必再掃一次同一份文字——這條路徑在每一次按鍵上。
    /// </remarks>
    public static SqlCompletionContext Analyze(string sql, int caretPosition)
    {
        if (sql is null)
        {
            throw new ArgumentNullException(nameof(sql));
        }

        if (caretPosition < 0 || caretPosition > sql.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(caretPosition));
        }

        var script = new SqlScriptTokens(sql);
        var context = Analyze(script, sql.Substring(0, caretPosition));

        // 游標在字串、註解或名字那一格裡，這一輪什麼都不建議，敘述有哪些資料來源也就無關。
        if (!SqlCompletionPolicy.OffersItems(context.Slot))
        {
            return context;
        }

        // 全域變數與敘述看得到哪些欄位無關，底下整趟範圍解析可以省下來。
        if (context.Target == CompletionTarget.GlobalVariable)
        {
            return context;
        }

        var tokens = script.All;

        // 變數只需要「這份指令碼裡出現過哪些 @名稱」，同樣不必解析範圍與欄位來源。
        // 資料表變數要多帶一份資料行清單：INSERT INTO @rows 提交之後展的是整句，
        // 而那份清單只存在於 DECLARE @rows TABLE (…) 裡。
        if (context.Target == CompletionTarget.Variable)
        {
            return context.WithScriptSources(Variables(tokens, caretPosition));
        }

        var resolved = WithSources(context, sql, tokens, caretPosition);

        // 片語收變數的那一格（SET 、EXEC ）同一份，併進那一格本來的名稱（EXEC 的暫存程序）：
        // 清單在空前綴就開好，打 @ 只是篩選它。
        return OffersPhraseVariables(context, tokens)
            ? resolved.WithScriptSources(resolved.ScriptSources.Concat(Variables(tokens, caretPosition)).ToArray())
            : resolved;
    }

    private static IReadOnlyList<SqlSuggestion> Variables(IReadOnlyList<SqlToken> tokens, int caretPosition) =>
        SqlScriptVariableSuggestions.Create(tokens, caretPosition, SqlScriptTableCollector.Collect(tokens));

    /// <summary>指令碼裡的名稱與敘述看得到的欄位來源，依目標只掃需要的那一份。</summary>
    private static SqlCompletionContext WithSources(
        SqlCompletionContext context,
        string sql,
        IReadOnlyList<SqlToken> tokens,
        int caretPosition)
    {
        // 執行個體名單與游標只要「這份指令碼寫過哪些」（COLLATE 之後、DECLARE c CURSOR），
        // 敘述有哪些資料來源與欄位都無關，底下整趟範圍解析可以省下來。
        if (SqlInstanceList.For(context.Target) is { } instanceList)
        {
            return context.WithScriptSources(instanceList.ScriptValues(sql, tokens, caretPosition));
        }

        if (context.Target == CompletionTarget.Cursor)
        {
            return context.WithScriptSources(SqlScriptObjectSuggestions.Cursors(tokens));
        }

        // 指派給游標變數的右邊只能是游標或 CURSOR 開頭的新定義，資料行與別名都接不上。目標仍是 Any：
        // 改成游標那一格會連 CURSOR 這個字一起濾掉，而那是這一格最常寫的。
        if (context.Target == CompletionTarget.Any && SqlCursorDeclaration.AssignsCursorVariable(tokens, context.TokenStart))
        {
            return context.WithScriptSources(SqlScriptObjectSuggestions.Cursors(tokens));
        }

        if (context.Target == CompletionTarget.Window)
        {
            return context.WithScriptSources(SqlScriptObjectSuggestions.Windows(sql, tokens, caretPosition));
        }

        var scope = SqlScopeAnalyzer.Analyze(sql, tokens, caretPosition);
        var resolver = new SqlColumnSourceResolver(sql, tokens);
        var withScope = context.WithScopeSources(resolver.ResolveAvailable(scope.ColumnTables));

        if (context.ColumnOwner is { } owner &&
            ResolveColumnOwner(owner, scope, resolver, tokens, caretPosition) is { } ownerColumns)
        {
            // 指派的左邊寫得出限定字（UPDATE l SET l.Fee =、MERGE 的 THEN UPDATE SET t.Fee =），別名與資料行同列：
            // 與 WHERE | 列別名同一份範圍。
            var ofOwner = withScope.AsColumnsOf(ownerColumns);

            return context.KeywordPosition == SqlKeywordPosition.SetTarget
                ? ofOwner.WithScriptSources(SqlScopeAliasSuggestions.Create(scope, resolver))
                : ofOwner;
        }

        // 游標查詢 FOR UPDATE OF 的清單寫的是那句查詢來源的資料行：來源可以不只一個，就是範圍裡那一份。
        // 與指派的左邊同理寫得出限定字（OF c.CopyNo），別名同列。
        if (context.Target == CompletionTarget.Any &&
            context.QualifierPath is null &&
            SqlCursorDeclaration.ListsUpdateColumns(tokens, LastTokenBefore(tokens, context.TokenStart)))
        {
            return withScope.AsColumnsOf(withScope.ScopeSources).WithScriptSources(SqlScopeAliasSuggestions.Create(scope, resolver));
        }

        if (context.QualifierPath is null)
        {
            // CTE、暫存資料表、資料表變數與暫存程序只存在於這份指令碼裡，中繼資料查不到它們。
            // 只在目標真的要這一類時才掃：這條路徑在每一次按鍵上。
            //
            // 別名也只存在於這一句裡，而且與欄位同格：欄位列得出來的地方就接得了
            // 限定它們的 a.，位置過濾對兩者是同一條（AcceptsNames）。
            return context.Target switch
            {
                CompletionTarget.DataSource =>
                    withScope.WithScriptSources(SqlScriptObjectSuggestions.DataSources(tokens, resolver, scope.TriggerTable)),
                CompletionTarget.Procedure =>
                    withScope.WithScriptSources(SqlScriptObjectSuggestions.Procedures(tokens)),
                CompletionTarget.Any or CompletionTarget.TableFunction =>
                    withScope.WithScriptSources(AliasesOf(scope, resolver, context.TokenStart)),
                _ => withScope
            };
        }

        // 前方關鍵字已經指定了物件類別（FROM、JOIN、EXEC…），代表游標正在輸入
        // 資料來源本身，此時點號前面必然是結構描述而不是別名：
        // FROM dbo.| 要列出 dbo 的物件，FROM u.| 這種寫法並不存在。
        //
        // APPLY 例外：CROSS APPLY a.Doc.nodes('…') 是對前面來源的 XML 資料行呼叫方法，
        // 限定字是看得到的別名時就是別名，解不開才回到結構描述；上面那一格因此也列別名。
        if (context.Target is not (CompletionTarget.Any or CompletionTarget.TableFunction))
        {
            return withScope;
        }

        // 多段的限定字不可能是別名：別名只有一段，而 LibArchive.dbo. 這種寫法
        // 說的是「哪一個資料庫的哪一個結構描述」。拿最右邊那一段去比對別名的話，
        // 剛好取名叫 dbo 的別名會讓清單改列它的欄位。
        // 游標所在的那個來源不算：CROSS APPLY dbo.| 的 dbo 自己就被讀成一個沒有別名的來源，
        // 而來源的引數也引用不到它自己的別名。
        if (!context.QualifierPath.IsLocal ||
            context.Qualifier is null ||
            !scope.TryResolve(context.Qualifier, out var table) ||
            table.Start <= caretPosition && caretPosition <= table.End)
        {
            return withScope;
        }

        // 資料表變數的欄位既不在指令碼裡也不在中繼資料裡，只能維持原本的
        // 結構描述解讀，讓使用者至少還看得到物件清單。
        var columns = resolver.Resolve(table);

        return columns is null ? withScope : withScope.AsColumnsOf(columns);
    }

    /// <summary>
    /// 攤平文法指定的資料行所屬資料表；解不開時回傳 null，清單照一般位置列。
    /// </summary>
    /// <remarks>
    /// 與限定字同一條解法：單段的名稱先當別名問敘述範圍（<c>UPDATE l SET … FROM dbo.Loan l</c>），
    /// 問不到才是它自己。游標在那張表自己的定義（<c>CREATE TABLE</c>、資料表變數、資料表型別）裡時，
    /// 答案是那份定義：表還不存在，或中繼資料還是改之前的樣子。
    /// </remarks>
    private static IReadOnlyList<SqlColumnSource>? ResolveColumnOwner(
        SqlTableReference owner,
        SqlStatementScope scope,
        SqlColumnSourceResolver resolver,
        IReadOnlyList<SqlToken> tokens,
        int caretPosition)
    {
        if (SqlScriptTableCollector.FindDefinition(tokens, caretPosition, owner) is { } defined)
        {
            return new[] { SqlColumnSource.FromNames(defined.ColumnNames, qualifier: null, defined.Name) };
        }

        var table = owner.SchemaName is null &&
            owner.DatabaseName is null &&
            owner.ServerName is null &&
            scope.TryResolve(owner.ObjectName, out var found)
                ? found
                : owner;

        return resolver.Resolve(table);
    }

    /// <summary>限定字的別名，加上 ORDER BY 引用得到的選取清單別名。</summary>
    private static IReadOnlyList<SqlSuggestion> AliasesOf(
        SqlStatementScope scope,
        SqlColumnSourceResolver resolver,
        int tokenStart)
    {
        var qualifiers = SqlScopeAliasSuggestions.Create(scope, resolver);
        var selected = SqlScopeAliasSuggestions.OrderByAliases(resolver, tokenStart);

        return selected.Count == 0 ? qualifiers : qualifiers.Concat(selected).ToArray();
    }

    /// <summary>空前綴就開的清單要不要放變數：片語那一格收變數，而且打 <c>@</c> 的話會列變數。</summary>
    /// <remarks>
    /// 剖析器只說得出那一格接不接 <c>@a</c>，說不出那是引用還是宣告：<c>CREATE PROCEDURE p </c> 之後的
    /// <c>@a int</c> 是新取的參數。這裡與 <see cref="AnalyzeVariable"/> 問同一個問題，兩條路才列出同一份：
    /// 游標那一格（<c>OPEN </c>、<c>FETCH NEXT FROM </c>）打 <c>@</c> 列的是名冊裡的游標變數，不是每一個變數。
    /// </remarks>
    private static bool OffersPhraseVariables(SqlCompletionContext context, IReadOnlyList<SqlToken> tokens)
    {
        if (!SqlCompletionPolicy.OffersPhraseVariables(context) || context.Target == CompletionTarget.Cursor)
        {
            return false;
        }

        var index = 0;

        while (index < tokens.Count && tokens[index].Start < context.TokenStart)
        {
            index++;
        }

        return !SqlScriptVariableSuggestions.IsDeclarationSlot(tokens, index);
    }

    /// <summary>
    /// 游標停在一個小老鼠開頭的詞元上。
    /// </summary>
    /// <remarks>
    /// 兩個小老鼠開頭的是系統的全域變數：那是一份封閉的清單，使用者打出
    /// <c>@@</c> 的當下就已經說完他要什麼了。
    ///
    /// 一個小老鼠開頭的是變數或參數，那要分兩種：他正在<b>宣告</b>一個新名字時
    /// 清單裡沒有一項會是對的，而彈出來的唯一效果是他順手按下 Enter，剛打的
    /// <c>@pub</c> 被換掉——那要按復原才救得回來；他正在<b>引用</b>時要的正是
    /// 上面幾行宣告過的名稱，與 CTE、暫存資料表完全同格。
    /// </remarks>
    private static SqlCompletionContext AnalyzeVariable(SqlScriptTokens script, string textBeforeCaret, int tokenStart, string prefix)
    {
        if (prefix.Length >= 2 && prefix[1] == '@')
        {
            return new SqlCompletionContext(
                SqlCompletionSlot.Grammar,
                tokenStart,
                prefix,
                CompletionTarget.GlobalVariable);
        }

        // 只吃詞元之前那一段：正在打的名字本身當然不算數，而這一段的詞法分析
        // 與一般位置的 SqlKeywordPositionAnalyzer 是同一個代價。
        var textBeforeToken = textBeforeCaret.Substring(0, tokenStart);
        var tokens = script.Before(tokenStart);

        if (SqlScriptVariableSuggestions.IsDeclarationSlot(tokens, tokens.Count))
        {
            return new SqlCompletionContext(SqlCompletionSlot.Name, tokenStart, prefix, CompletionTarget.Any);
        }

        // INSERT INTO @rows 與 MERGE INTO @rows 提交之後要展開的是整句，與
        // INSERT INTO dbo.Loan 完全同格——差別只在清單裡放的是他自己宣告的名稱。
        // 少了這兩行的症狀是：資料表變數選得到，卻只補了一個名稱，
        // 每一個欄位仍然要自己打一遍。
        //
        // 只收資料來源位置：EXEC dbo.p @ 的 @ 後面是引數而不是那句話的目標，
        // 在那裡帶著 ExecuteCall 會讓提交去展開一個變數。
        // 變數那一格不會是第一層物件的名稱（DROP TABLE @t 不是 T-SQL），不問種類。
        var statementTarget = DetermineTarget(
            CodeBefore(textBeforeToken, tokens),
            tokens,
            textBeforeToken,
            objectName: null,
            out var keywordStart,
            out var intent);

        // 游標那一格（DEALLOCATE @、FETCH NEXT FROM @）要的是游標變數，名冊與具名游標同一份。
        if (statementTarget == CompletionTarget.Cursor)
        {
            return new SqlCompletionContext(SqlCompletionSlot.Grammar, tokenStart, prefix, CompletionTarget.Cursor);
        }

        if (statementTarget != CompletionTarget.DataSource)
        {
            keywordStart = -1;
            intent = CompletionIntent.Reference;
        }

        // EXEC dbo.usp_Renew @| 的位置除了他自己的變數，還要列出那個程序的參數。
        // 參數在中繼資料裡，這裡只記下他在呼叫誰。
        var executedModule = SqlExecutedModule.Find(tokens);

        return new SqlCompletionContext(
            SqlCompletionSlot.Grammar,
            tokenStart,
            prefix,
            CompletionTarget.Variable,
            targetKeywordStart: keywordStart,
            intent: intent,
            executedModule: executedModule,
            expectsScalar: ExpectsScalar(tokens, textBeforeToken, statementTarget, executedModule));
    }

    /// <summary>
    /// 小老鼠這一格只收純量運算式，見 <see cref="SqlCompletionContext.ExpectsScalar"/>。
    /// </summary>
    /// <remarks>
    /// 列的是整張資料表放得進來的位置，其餘一律算純量。反過來列純量位置的話
    /// 永遠列不完：選取清單、WHERE、ON、SET 的右邊、CASE、運算子之後、函式引數……
    /// 而漏掉的那一格就是一行執行不了的 SQL。
    /// </remarks>
    private static bool ExpectsScalar(
        IReadOnlyList<SqlToken> tokens,
        string textBeforeToken,
        CompletionTarget statementTarget,
        SqlExecutedModule? executedModule)
    {
        // FROM、JOIN、INTO、USING、APPLY 與 DML 動詞的目標（DELETE @rows、INSERT @rows 省略了 FROM、INTO），以及 EXEC 的引數。
        if (statementTarget is CompletionTarget.DataSource or CompletionTarget.TableFunction ||
            executedModule is not null)
        {
            return false;
        }

        if (ContinuesDataSourceList(tokens, SqlKeywordPositionAnalyzer.Analyze(tokens, textBeforeToken).Keywords))
        {
            return false;
        }

        // 使用者自訂模組的引數可能是資料表值參數（dbo.fn(@rows)），內建函式的不會。
        // 名稱不在內建目錄裡就當成自訂模組：包錯的 dbo.fn([@rows]) 會指到一個叫
        // @rows 的資料行，而使用者要限定欄位時自己補方括號只多兩個字。
        var call = SqlCallSignature.Resolve(textBeforeToken, textBeforeToken.Length);

        return call is null ||
            (!call.IsQualified &&
             SqlFunctionCatalog.TryGetSignature(
                 textBeforeToken.Substring(call.NameStart, call.NameEnd - call.NameStart),
                 out _));
    }

    /// <summary>
    /// 游標還在同一個 FROM／JOIN 清單裡，也就是逗號之後的下一個資料來源。
    /// </summary>
    /// <remarks>
    /// 判斷本身不重寫：<see cref="SqlKeywordPositionAnalyzer"/> 的
    /// <see cref="SqlKeywordPosition.DataSource"/> 說的就是這件事，
    /// 各寫一份的症狀是關鍵字清單與物件清單對同一個逗號各有一套說法。
    ///
    /// 只多問一次括號。位置分析找子句錨點時會穿過還沒關上的左括號——
    /// <c>SELECT COUNT(a, </c> 的位置本來就該由外層的 SELECT 決定——但那也讓
    /// <c>INSERT INTO T (a, </c> 的資料行清單拿到資料來源的位置，而那裡要的是
    /// T 的資料行，不是另一張資料表。括號裡裝的是一個查詢時仍然算數：
    /// 那是衍生資料表自己的 FROM 清單。
    /// </remarks>
    private static bool ContinuesDataSourceList(
        IReadOnlyList<SqlToken> tokens,
        SqlKeywordPosition keywordPosition)
    {
        if (keywordPosition != SqlKeywordPosition.DataSource)
        {
            return false;
        }

        var unclosed = SqlTokenNavigator.FindUnclosedParenthesis(tokens, tokens.Count - 1);

        return unclosed < 0 || SqlTokenNavigator.OpensQuery(tokens, unclosed);
    }

    /// <summary>
    /// 名稱那一格是不是第一層物件的既有名稱（<c>ALTER PROCEDURE </c>、<c>DROP TABLE IF EXISTS dbo.</c>、<c>DROP TABLE #a, </c>）。
    /// </summary>
    /// <remarks>
    /// 判斷與目錄物件同一條（<see cref="SqlCatalogEntityPosition.ResolveObject"/>），問的是這個名稱起點之前那一格：
    /// 限定字之後（<c>dbo.</c>）與 DROP 名稱清單的逗號之後（<c>DROP TABLE #a, </c>）游標處的片語都已經走過種類，
    /// 認不出前面寫的是哪一種。DROP 一次刪得了幾個，清單往回退到第一個名稱；其他動詞一次只有一個名稱。
    /// 只有起點往前退了才要再做一次位置分析。
    /// </remarks>
    /// <param name="qualifierStart">限定字的起點；沒有限定字時為 -1。</param>
    private static SqlObjectNameSlot? ObjectNameSlot(
        IReadOnlyList<SqlToken> tokens,
        string textBeforeToken,
        SqlCaretPosition caret,
        int qualifierStart)
    {
        var count = 0;

        while (count < tokens.Count && (qualifierStart < 0 || tokens[count].Start < qualifierStart))
        {
            count++;
        }

        var listed = false;

        while (count >= 2 && tokens[count - 1].IsPunctuation(",") && SqlTokenNavigator.IsNamePart(tokens[count - 2]))
        {
            count = SqlTokenNavigator.SkipQualifiedNameBackward(tokens, count - 2);
            listed = true;
        }

        if (count == tokens.Count)
        {
            return SqlCatalogEntityPosition.ResolveObject(tokens, caret.Phrase);
        }

        var before = tokens.Take(count).ToArray();
        var phrase = SqlKeywordPositionAnalyzer.Analyze(before, textBeforeToken.Substring(0, tokens[count].Start)).Phrase;
        var slot = SqlCatalogEntityPosition.ResolveObject(before, phrase);

        return listed && slot is not null && !before.Any(token => token.Start == slot.VerbStart && token.IsKeyword("DROP"))
            ? null
            : slot;
    }

    /// <summary>
    /// 依游標前方的關鍵字判斷應該建議哪一類物件，並回報該關鍵字的起點。
    /// </summary>
    /// <param name="text"><paramref name="textBeforeToken"/> 去掉尾端空白，或再剝掉限定字的那一段。</param>
    /// <param name="tokens"><paramref name="textBeforeToken"/> 的詞元：FROM 要問它所屬的動詞。</param>
    /// <param name="textBeforeToken">游標前、不含正在輸入的詞元的文字。</param>
    /// <param name="objectName">第一層物件的名稱格；變數那一格不問。</param>
    private static CompletionTarget DetermineTarget(
        string text,
        IReadOnlyList<SqlToken> tokens,
        string textBeforeToken,
        SqlObjectNameSlot? objectName,
        out int keywordStart,
        out CompletionIntent intent)
    {
        // 游標名稱那一格：OPEN、CLOSE、DEALLOCATE、FETCH [… FROM]、WHERE CURRENT OF 之後，中間可以夾 GLOBAL。
        // 判準與位置分析同一條（SqlStatementBoundaries.IntroducesCursor）；排在 FROM 之前，
        // FETCH NEXT FROM 才不會被那一條收成「判不出名稱種類」。
        intent = CompletionIntent.Reference;
        keywordStart = FindPreviousTokenStart(text, text.Length);

        if (IntroducesCursor(tokens, textBeforeToken, keywordStart))
        {
            return CompletionTarget.Cursor;
        }

        // ALTER、DROP、TRUNCATE、ENABLE 這些動詞之後的種類（ALTER PROCEDURE、DROP TABLE IF EXISTS）由名稱格片語推出，
        // 與目錄物件同一條規則，不逐句手寫：漏掉的那一種沒有任何徵兆，只是使用者在那個位置沒有清單。
        // ALTER 之後要放進完整定義，因此與 EXEC 之類的單純參考分開表示；放不放得進由物件自己答（IsModule）。
        if (objectName is not null)
        {
            keywordStart = objectName.VerbStart;
            intent = objectName.Alters ? CompletionIntent.AlterDefinition : CompletionIntent.Reference;
            return objectName.Target;
        }

        // INSERT INTO 之後選一張資料表，要的幾乎不會是「只把名稱補上」——那句話還沒寫完。
        // 光看 INTO 分不出來：SELECT … INTO #tmp 的 INTO 後面是一個還不存在的新名稱，
        // 展開成 INSERT 骨架會蓋掉他正在取的名字。所以認的是 INSERT [INTO]。
        //
        // MERGE 與 INSERT 同一條理由，而且更成立：那句話還沒寫完，
        // 而 MERGE 是三個子句都要逐欄重打的語句。INTO 兩種都可以省略（INSERT dbo.T、MERGE dbo.T AS t），
        // 兩種寫法都要認——漏掉哪一種都是那個寫法安靜地退化成只補名稱。
        // 這一條必須排在下面單獨的 INTO 之前，否則 INSERT INTO 會被那一條接走。
        intent = CompletionIntent.InsertStatement;

        if (EndsWithKeywords(text, "INSERT", "INTO", out keywordStart))
        {
            return CompletionTarget.DataSource;
        }

        intent = CompletionIntent.MergeStatement;

        if (EndsWithKeywords(text, "MERGE", "INTO", out keywordStart))
        {
            return CompletionTarget.DataSource;
        }

        // 動詞或它的 TOP 子句之後是動詞的目標，DELETE、INSERT、MERGE 省略了 FROM、INTO 也一樣
        // （判準見 SqlStatementBoundaries.FindDmlTarget）。夾著 TOP 的不展開：骨架從動詞寫起，會蓋掉那個 TOP。
        if (FindDmlTarget(tokens, textBeforeToken, text.Length) is { } verb)
        {
            intent = verb.End != text.Length ? CompletionIntent.Reference
                : verb.IsKeyword("INSERT") ? CompletionIntent.InsertStatement
                : verb.IsKeyword("MERGE") ? CompletionIntent.MergeStatement
                : CompletionIntent.Reference;
            keywordStart = verb.Start;
            return CompletionTarget.DataSource;
        }

        intent = CompletionIntent.ExecuteCall;

        if (EndsWithKeyword(text, "EXEC", out keywordStart) ||
            EndsWithKeyword(text, "EXECUTE", out keywordStart))
        {
            return CompletionTarget.Procedure;
        }

        intent = CompletionIntent.Reference;

        // EXEC … WITH RESULT SETS (AS OBJECT 取的是資料表、檢視或資料表值函式的資料行形狀，AS TYPE 取資料表型別的。
        // 這兩格與 NEXT VALUE FOR 前面寫的不是種類，名稱格的規則推不出來。
        if (EndsWithKeywords(text, "AS", "OBJECT", out keywordStart))
        {
            return CompletionTarget.DataSource;
        }

        if (EndsWithKeywords(text, "AS", "TYPE", out keywordStart))
        {
            return CompletionTarget.TableType;
        }

        // NEXT VALUE FOR 的尾巴就是 VALUE FOR；再往前的 NEXT 不必看。
        if (EndsWithKeywords(text, "VALUE", "FOR", out keywordStart))
        {
            return CompletionTarget.Sequence;
        }

        // USE 開始一句才接資料庫；函式引數裡的 USE（AI_GENERATE_EMBEDDINGS(x USE MODEL m)）接的是片語的字，
        // 判準與位置分析同一條（SqlStatementBoundaries.IsStatementHead）。
        if (EndsWithKeyword(text, "USE", out keywordStart))
        {
            if (StartsStatementAt(tokens, textBeforeToken, keywordStart))
            {
                return CompletionTarget.Database;
            }

            keywordStart = -1;
            return CompletionTarget.Any;
        }

        // CROSS／OUTER APPLY 之後文法上只接得了資料表值函式與衍生資料表，資料表
        // 本身放在那裡雖然剖析得過卻沒有意義。認的是 APPLY 一個字：前面那個
        // CROSS／OUTER 不改變後面要什麼，多比一次只是多一條會漏的路。
        if (EndsWithKeyword(text, "APPLY", out keywordStart))
        {
            return CompletionTarget.TableFunction;
        }

        // USING 與 FROM 是同一條文法（MERGE 的來源）。SqlKeywordPositionAnalyzer 與
        // SqlScopeAnalyzer 早就這樣歸類，只有這一份漏掉——症狀是 USING 之後完全沒有
        // 清單，而使用者看不出它和 FROM 之後有什麼不同。
        //
        // FROM、INTO 另問它所屬的動詞：RESTORE … FROM、REVOKE … FROM 之後不是資料表，
        // 判準與位置分析、範圍分析同一條（SqlStatementBoundaries.IntroducesDataSource）。
        // 不接資料表的 INTO 只有 FETCH 的，後面是變數清單。
        var into = EndsWithKeyword(text, "INTO", out keywordStart);

        if (into || EndsWithKeyword(text, "FROM", out keywordStart))
        {
            if (IntroducesDataSource(tokens, textBeforeToken, keywordStart))
            {
                return CompletionTarget.DataSource;
            }

            keywordStart = -1;
            return into ? CompletionTarget.Variable : CompletionTarget.Any;
        }

        if (EndsWithKeyword(text, "JOIN", out keywordStart) ||
            EndsWithKeyword(text, "USING", out keywordStart))
        {
            return CompletionTarget.DataSource;
        }

        keywordStart = -1;
        return CompletionTarget.Any;
    }

    /// <summary>從 <paramref name="keywordStart"/> 開始的 FROM 或 INTO 後面接資料來源。</summary>
    private static bool IntroducesDataSource(IReadOnlyList<SqlToken> tokens, string textBeforeToken, int keywordStart)
    {
        var index = FindTokenAt(tokens, keywordStart);

        // 文字與詞元對不起來（關鍵字寫在尾端的註解裡），照舊當成資料來源。
        return index < 0 || new SqlStatementBoundaries(textBeforeToken, tokens).IntroducesDataSource(index);
    }

    /// <summary>
    /// 結束在 <paramref name="end"/> 之前的最後一個詞元之後是 DML 動詞的目標時回傳那個動詞。
    /// </summary>
    /// <remarks>TOP 子句以右括號結尾，不能照關鍵字那樣從字元往回找詞元的起點。</remarks>
    private static SqlToken? FindDmlTarget(IReadOnlyList<SqlToken> tokens, string textBeforeToken, int end)
    {
        var index = LastTokenBefore(tokens, end);

        return index >= 0 && new SqlStatementBoundaries(textBeforeToken, tokens).FindDmlTarget(index) is var verb and >= 0
            ? tokens[verb]
            : null;
    }

    /// <summary>從 <paramref name="keywordStart"/> 開始的關鍵字是一句的開頭。</summary>
    private static bool StartsStatementAt(IReadOnlyList<SqlToken> tokens, string textBeforeToken, int keywordStart)
    {
        var index = FindTokenAt(tokens, keywordStart);

        // 文字與詞元對不起來（關鍵字寫在尾端的註解裡），照舊當成一句的開頭。
        return index < 0 || new SqlStatementBoundaries(textBeforeToken, tokens).IsStatementHead(index);
    }

    /// <summary>從 <paramref name="tokenStart"/> 開始的詞元之後是游標名稱。</summary>
    private static bool IntroducesCursor(IReadOnlyList<SqlToken> tokens, string textBeforeToken, int tokenStart)
    {
        var index = FindTokenAt(tokens, tokenStart);

        return index >= 0 && new SqlStatementBoundaries(textBeforeToken, tokens).IntroducesCursor(index);
    }

    /// <summary>結束在 <paramref name="position"/> 之前的最後一個詞元；沒有時為 -1。</summary>
    private static int LastTokenBefore(IReadOnlyList<SqlToken> tokens, int position)
    {
        var index = tokens.Count - 1;

        while (index >= 0 && tokens[index].End > position)
        {
            index--;
        }

        return index;
    }

    /// <summary>從 <paramref name="start"/> 開始的詞元；文字與詞元對不起來時為 -1。</summary>
    private static int FindTokenAt(IReadOnlyList<SqlToken> tokens, int start)
    {
        for (var index = tokens.Count - 1; index >= 0 && tokens[index].Start >= start; index--)
        {
            if (tokens[index].Start == start)
            {
                return index;
            }
        }

        return -1;
    }

    private static bool EndsWithKeywords(string text, string first, string second, out int keywordStart) =>
        EndsWithKeyword(text, text.Length, second, out keywordStart) &&
        EndsWithKeyword(text, SkipWhitespaceBackward(text, keywordStart), first, out keywordStart);

    private static bool EndsWithKeyword(string text, string keyword, out int keywordStart) =>
        EndsWithKeyword(text, text.Length, keyword, out keywordStart);

    /// <summary><paramref name="end"/> 之前的那個字是不是 <paramref name="keyword"/>。</summary>
    /// <remarks>
    /// 只比索引，不取子字串：<see cref="DetermineTarget"/> 每按一鍵問二十幾次，而
    /// <paramref name="text"/> 是游標前的整份指令碼，切一次就是複製一次。
    /// </remarks>
    private static bool EndsWithKeyword(string text, int end, string keyword, out int keywordStart)
    {
        var start = FindPreviousTokenStart(text, end);
        var matches = end - start == keyword.Length &&
            string.Compare(text, start, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) == 0;

        keywordStart = matches ? start : -1;
        return matches;
    }

    /// <summary>
    /// 剝掉游標前方的限定字，回傳它的完整位置。
    /// </summary>
    /// <param name="beforeQualifier">
    /// 整串限定字<b>之前</b>的文字，供 <see cref="DetermineTarget"/> 判斷位置。
    /// 沒有限定字或限定字不合法時等於原文。
    /// </param>
    /// <param name="qualifierStart">
    /// 整串限定字在原文中的起點；沒有限定字或限定字不合法時為 -1。
    /// 用途見 <see cref="SqlCompletionContext.QualifierStart"/>。
    /// </param>
    /// <remarks>
    /// 一路往左剝，不是只剝一段：<c>LibArchive.dbo.</c> 與 <c>dbo.</c> 在文字上只差
    /// 一段，要的東西卻在不同的資料庫裡。只剝一段有兩個症狀，而兩個都沒有徵兆——
    /// 清單列出目前連線的 dbo 物件，而 <paramref name="beforeQualifier"/> 停在
    /// <c>FROM LibArchive.</c> 上，位置判斷連 <c>FROM</c> 都看不到。
    ///
    /// 超過上限就整個不認。取最右邊三段的話，使用者打錯的一串名稱會安靜地
    /// 變成一個查得到的東西。
    /// </remarks>
    private static SqlObjectPath? ExtractQualifierPath(
        string text,
        out string beforeQualifier,
        out int qualifierStart)
    {
        beforeQualifier = text;
        qualifierStart = -1;

        if (!text.EndsWith(".", StringComparison.Ordinal))
        {
            return null;
        }

        var parts = new List<string>(SqlObjectPath.MaximumQualifierParts);
        var remaining = text.Length;

        // 多讀一段才停，好讓超出上限的情形被 TryParseQualifier 擋下來而不是悄悄截短。
        while (remaining > 0 && text[remaining - 1] == '.' &&
               parts.Count <= SqlObjectPath.MaximumQualifierParts)
        {
            var beforeDot = SkipWhitespaceBackward(text, remaining - 1);

            if (beforeDot > 0 && text[beforeDot - 1] == ']')
            {
                var openingBracket = text.LastIndexOf('[', beforeDot - 1);

                if (openingBracket < 0)
                {
                    break;
                }

                parts.Insert(0, SqlIdentifier.Unquote(text.Substring(openingBracket, beforeDot - openingBracket)));
                remaining = SkipWhitespaceBackward(text, openingBracket);
                continue;
            }

            // 空段是 LibArchive.. 這種省略結構描述的寫法。每一圈至少吃掉一個點號，
            // 所以空段不會讓迴圈停不下來。
            var segmentStart = FindPreviousTokenStart(text, beforeDot);
            parts.Insert(0, text.Substring(segmentStart, beforeDot - segmentStart));
            remaining = SkipWhitespaceBackward(text, segmentStart);
        }

        if (!SqlObjectPath.TryParseQualifier(parts, out var path))
        {
            return null;
        }

        beforeQualifier = text.Substring(0, remaining);

        // 剝到最後剩下的那一段是限定字之前的文字，而每一圈都剝掉了尾端空白，
        // 所以限定字真正的起點是它後面第一個非空白字元——中間允許有空白
        // （LibArchive . dbo . 是合法的 T-SQL），連空白一起算進去的話，
        // 整句展開會把使用者打的那幾個空白也搬進重組出來的名稱裡。
        qualifierStart = remaining;

        while (qualifierStart < text.Length && char.IsWhiteSpace(text[qualifierStart]))
        {
            qualifierStart++;
        }

        return path;
    }

    /// <summary>
    /// 這個字元可不可以構成識別字的一部分。
    /// </summary>
    /// <remarks>
    /// 公開出來是為了讓「要不要重開建議清單」的判斷用同一套字元分類。
    /// 那個判斷的前提正是「使用者剛輸入的字元結束了前一個詞元」，
    /// 兩邊各寫一份的話，分岔的症狀是某些字元之後清單該開卻不開。
    /// </remarks>
    public static bool IsIdentifierCharacter(char value) => IsTokenCharacter(value);

    private static SqlCompletionContext Inert(int tokenStart)
    {
        return new SqlCompletionContext(SqlCompletionSlot.Inert, tokenStart, string.Empty, CompletionTarget.Any);
    }

    /// <summary>
    /// 游標落在一個數值常值裡：正在打的詞元以數字開頭，或者點號前面那一段以數字開頭。
    /// </summary>
    /// <remarks>
    /// 後者是 <c>1.</c> 與 <c>Price &gt; 12.</c>：數字在點號前面，文字上與
    /// <c>dbo.</c> 一樣是「限定字加點號」（<c>1.e5</c> 的 <c>e</c> 也是）。當成限定字的話，平台自己在點號
    /// 觸發時清單就以限定字 <c>1</c> 開出來了。
    ///
    /// 方括號裡的不算：連結伺服器可以直接以位址命名（<c>[192.0.2.10].</c>），
    /// 方括號已經把「這是識別字」說完了——而它在這裡本來就走不到數字那一格，
    /// 往回找詞元起點時第一個字元是 <c>]</c>。
    /// </remarks>
    private static bool IsInNumericLiteral(string text, int tokenStart, string beforeToken)
    {
        if (tokenStart < text.Length && char.IsDigit(text[tokenStart]))
        {
            return true;
        }

        return FindSegmentBeforeDot(beforeToken) is { Length: > 0 } segment &&
            char.IsDigit(segment[0]);
    }

    /// <summary>
    /// 點號前面是一個變數，而它不是這份指令碼宣告過的資料表變數。
    /// </summary>
    /// <remarks>
    /// 與數值常值同一類：文字上是「限定字加點號」，其實不是限定字。純量變數後面的點號
    /// 是 xml 型別的方法呼叫（<c>@x.value(</c>、<c>@x.nodes(</c>），當成限定字的話
    /// 點號一打就以結構描述 <c>@x</c> 開出整個資料庫的物件清單。
    ///
    /// 資料表變數例外：<c>@rows.</c> 之後要的正是它的資料行。分辨靠的是宣告
    /// （<c>DECLARE @rows TABLE (…)</c>），而宣告必然寫在使用之前，游標前方的詞元就夠。
    /// 名冊只在點號前面真的是變數時才收，一般的限定字不付這一趟。
    /// </remarks>
    private static bool QualifiesScalarVariable(string beforeToken, IReadOnlyList<SqlToken> tokens)
    {
        return FindSegmentBeforeDot(beforeToken) is { Length: > 0 } segment &&
            segment[0] == '@' &&
            !SqlScriptTableCollector.Collect(tokens).ContainsKey(segment);
    }

    /// <summary>程式碼以「一段名稱加點號」結尾時回傳那一段，否則 null。</summary>
    private static string? FindSegmentBeforeDot(string beforeToken)
    {
        var index = beforeToken.Length;

        if (index == 0 || beforeToken[index - 1] != '.')
        {
            return null;
        }

        var segmentEnd = SkipWhitespaceBackward(beforeToken, index - 1);
        var segmentStart = FindPreviousTokenStart(beforeToken, segmentEnd);

        return beforeToken.Substring(segmentStart, segmentEnd - segmentStart);
    }

    /// <summary>
    /// 正在輸入的詞元之前的程式碼：剝到最後一個詞元的結尾，尾端的空白與註解都不算。
    /// </summary>
    /// <remarks>
    /// 往回讀字面值的判斷（限定字的點號、數值、前一個關鍵字）都讀這一份。讀原文的話，
    /// 註解的最後一個字會被當成程式碼：<c>-- Uses Lib_Reader.</c> 下一行打的字變成
    /// 點號之後的名稱，關鍵字全被目標過濾擋掉；<c>-- 1.</c> 讓下一行成了數值常值。
    /// 詞法分析本來就略過註解，以它的最後一個詞元為界就只有一條規則。
    /// </remarks>
    private static string CodeBefore(string textBeforeToken, IReadOnlyList<SqlToken> tokens)
    {
        return tokens.Count == 0
            ? string.Empty
            : textBeforeToken.Substring(0, tokens[tokens.Count - 1].End);
    }

    private static int SkipWhitespaceBackward(string text, int end)
    {
        while (end > 0 && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return end;
    }

    private static int FindTokenStart(string text)
    {
        return FindPreviousTokenStart(text, text.Length);
    }

    private static int FindPreviousTokenStart(string text, int end)
    {
        var index = end;

        while (index > 0 && IsTokenCharacter(text[index - 1]))
        {
            index--;
        }

        return index;
    }

    /// <remarks>
    /// 小老鼠算在內，而且必須算在內：<c>@@ROW</c> 的詞元起點要落在第一個小老鼠上，
    /// 否則適用範圍只蓋住 <c>ROW</c>，提交 <c>@@ROWCOUNT</c> 之後編輯器裡會留下
    /// <c>@@@@ROWCOUNT</c>。變數名稱同理。
    /// </remarks>
    private static bool IsTokenCharacter(char value)
    {
        return char.IsLetterOrDigit(value) || value == '_' || value == '#' || value == '@';
    }
}
