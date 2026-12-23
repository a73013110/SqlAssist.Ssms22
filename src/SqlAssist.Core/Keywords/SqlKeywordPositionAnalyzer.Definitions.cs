using System;
using System.Collections.Generic;
using SqlAssist.Core.Completion;
using SqlAssist.Core.Parsing;

namespace SqlAssist.Core.Keywords;

// DDL 自己取的名字、資料行定義與模組標頭。
public sealed partial class SqlKeywordPositionAnalyzer
{
    /// <summary>
    /// <c>CREATE</c> 之後寫完這幾個字，下一格是物件的名稱；字數多的在前，每一種帶著那一格是哪一種名字。
    /// </summary>
    /// <remarks>
    /// 不手寫：產生器從 <c>CREATE</c> 一路展開到名稱為止（<c>SYMMETRIC KEY</c>、<c>UNIQUE CLUSTERED INDEX</c>、
    /// <c>OR ALTER PROCEDURE</c>）。手寫的名單只收得到常用的十幾種，其餘種類的名稱格整份目錄全部進場。
    /// 那一格是什麼名字見 <see cref="CreatedNameSlot"/>。
    /// </remarks>
    private static readonly (string[] Words, bool MayExist, bool SchemaQualified)[] CreatedKinds = BuildCreatedKinds();

    /// <summary>標頭以 <c>AS</c> 結束、後面接主體的物件種類。</summary>
    private static readonly HashSet<string> ModuleKinds =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "PROCEDURE", "PROC", "FUNCTION", "TRIGGER", "VIEW"
        };

    /// <summary>
    /// <paramref name="last"/> 這一格是使用者正要取的新名字，或可能是。
    /// </summary>
    /// <remarks>
    /// 四種都是「前面的字已經說完這裡要一個還不存在的名稱」：
    ///
    /// <list type="bullet">
    /// <item><c>CREATE PROCEDURE </c>、<c>CREATE UNIQUE INDEX </c>、<c>CREATE SYMMETRIC KEY </c> 這類建立敘述的物件名稱（<see cref="CreatedKinds"/>），
    /// 哪一段是新名字見 <see cref="CreatedNameSlot"/>。<c>ALTER PROCEDURE </c> 要的是既有物件，不在這裡。</item>
    /// <item><c>SELECT … INTO </c> 的目標。<c>INSERT INTO </c>、<c>MERGE INTO </c> 要的是
    /// 既有資料表，<c>FETCH … INTO </c> 與 <c>OUTPUT … INTO </c> 的子句錨點不是 SELECT，
    /// 都不在這裡。</item>
    /// <item>一句開頭的 <c>WITH </c> 與 <c>WITH c AS (…), </c> 的 CTE 名稱。資料表提示與選項的
    /// <c>WITH</c> 不是一句的開頭，見 <see cref="IsStatementHead"/>。內嵌資料表值函式的 <c>RETURN (WITH </c>
    /// 也是：RETURN 接的運算式不會以 WITH 開頭。</item>
    /// </list>
    ///
    /// 帶限定字時一樣：<c>CREATE PROCEDURE dbo.</c> 的點號由 <see cref="AnalyzeAt"/>
    /// 剝掉之後回到這裡，<paramref name="qualified"/> 記著剝過。
    /// </remarks>
    private bool TryResolveNewName(int last, bool qualified, out SqlCaretPosition caret)
    {
        var token = tokens[last];

        if (token.IsPunctuation(",") && last >= 1 && EndsCommonTableExpression(last - 1))
        {
            caret = new SqlCaretPosition(SqlKeywordPosition.Any, SqlCompletionSlot.Name);
            return true;
        }

        if (token.IsKeyword("WITH") && (IsStatementHead(last) || OpensReturnedQuery(last)))
        {
            caret = new SqlCaretPosition(SqlKeywordPosition.Any, SqlCompletionSlot.Name);
            return true;
        }

        // 具名視窗與 CTE 同一種格子：WINDOW 之後與上一項寫完的逗號之後是新取的名字。
        if ((token.IsKeyword("WINDOW") && IsBareKeyword(last)) || SqlWindowClause.EndsDefinition(tokens, last))
        {
            caret = new SqlCaretPosition(SqlKeywordPosition.Any, SqlCompletionSlot.Name);
            return true;
        }

        // 新資料表寫完之後接的是 FROM、WHERE。
        if (token.IsKeyword("INTO") && IsSelectInto(last))
        {
            caret = new SqlCaretPosition(SqlKeywordPosition.SelectIntoTail, SqlCompletionSlot.Name);
            return true;
        }

        if (token.Kind == SqlTokenKind.Identifier &&
            !token.IsQuoted &&
            FindCreatedKind(last, endsAt: true) is { } kind)
        {
            caret = CreatedNameSlot(kind, qualified);
            return true;
        }

        caret = default;
        return false;
    }

    /// <summary>
    /// 建立敘述的物件種類：<paramref name="endsAt"/> 為真時是以 <paramref name="index"/> 結尾、前面緊接 CREATE 的那一種，
    /// 否則是 <paramref name="index"/> 的 CREATE 之後寫的那一種；都不是回 null。
    /// 權限清單的一項不是建立敘述：<c>GRANT CREATE TABLE </c>之後是 TO，不是新資料表的名稱。
    /// </summary>
    private (string[] Words, bool MayExist, bool SchemaQualified)? FindCreatedKind(int index, bool endsAt)
    {
        foreach (var kind in CreatedKinds)
        {
            var create = endsAt ? index - kind.Words.Length : index;

            if (create >= 0 &&
                create + kind.Words.Length < tokens.Count &&
                tokens[create].IsKeyword("CREATE") &&
                !NamesPermission(create) &&
                WritesWords(create + 1, kind.Words))
            {
                return kind;
            }
        }

        return null;
    }

    /// <summary>從 <paramref name="start"/> 起的詞元正好寫著 <paramref name="words"/>。</summary>
    private bool WritesWords(int start, string[] words)
    {
        for (var offset = 0; offset < words.Length; offset++)
        {
            if (!tokens[start + offset].IsKeyword(words[offset]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>建立敘述的名稱那一格，名稱寫到 <paramref name="qualified"/> 那一段時是什麼名字。</summary>
    /// <remarks>
    /// 一條規則：<b>這一段列得出東西就是「可能是名字」，列不出才是新名字</b>。列得出的有三種：
    /// 那一格可能是既有物件（<c>CREATE OR ALTER</c>）、也接得上別的字（<c>CREATE DATABASE SCOPED</c>），
    /// 或是還沒寫限定字而名稱寫得出結構描述（<c>CREATE PROCEDURE dbo.p</c> 的 <c>dbo</c>）——新的只有最後一段。
    /// 前兩種每一段都照目標列既有的名稱，結構描述已在其中；只剩第三種的那一段只列結構描述
    /// （<see cref="SqlCaretPosition.NewNameQualifier"/>），點號之後回到新名字。
    /// </remarks>
    private static SqlCaretPosition CreatedNameSlot((string[] Words, bool MayExist, bool SchemaQualified) kind, bool qualified)
    {
        if (kind.MayExist)
        {
            return new SqlCaretPosition(SqlKeywordPosition.Any, SqlCompletionSlot.MaybeName);
        }

        return kind.SchemaQualified && !qualified
            ? new SqlCaretPosition(SqlKeywordPosition.Any, SqlCompletionSlot.MaybeName, newNameQualifier: true)
            : new SqlCaretPosition(SqlKeywordPosition.Any, SqlCompletionSlot.Name);
    }

    private static (string[] Words, bool MayExist, bool SchemaQualified)[] BuildCreatedKinds()
    {
        var kinds = new List<(string[] Words, bool MayExist, bool SchemaQualified)>();

        foreach (var (kind, alsoWords, schemaQualified) in SqlKeywordCatalogData.CreatedKinds)
        {
            var mayExist = alsoWords || kind.StartsWith("OR ALTER ", StringComparison.OrdinalIgnoreCase);
            kinds.Add((kind.Split(' '), mayExist, schemaQualified));
        }

        kinds.Sort((left, right) => right.Words.Length.CompareTo(left.Words.Length));
        return kinds.ToArray();
    }

    /// <summary><paramref name="into"/> 是 <c>SELECT … INTO</c> 的 INTO。</summary>
    private bool IsSelectInto(int into)
    {
        return into >= 1 &&
            !tokens[into - 1].IsKeyword("INSERT") &&
            !tokens[into - 1].IsKeyword("MERGE") &&
            FindClausePosition(into - 1) == SqlKeywordPosition.SelectListTail;
    }

    /// <summary>
    /// <paramref name="open"/> 的左括號開啟的是資料行定義清單。
    /// </summary>
    /// <remarks>
    /// 一條規則：<b>左括號前面是一份資料列的定義標頭</b>。三種標頭——
    /// 資料表的名稱（<c>CREATE TABLE t (</c>、<c>CREATE EXTERNAL TABLE t (</c>，種類取自
    /// <see cref="CreatedKinds"/> 裡以 TABLE 結尾的那幾種；大量載入的 <c>INSERT BULK t (</c>）、資料表型別（<c>DECLARE @t TABLE (</c>、
    /// <c>RETURNS @t TABLE (</c>、CLR 函式的 <c>RETURNS TABLE (</c>、<c>CREATE TYPE x AS TABLE (</c>），以及資料列集函式的結構描述
    /// （<c>OPENJSON(@j) WITH (</c>、<c>OPENXML(@h, '/r') WITH (</c>）。
    /// 這一層的每一項開頭是新資料行名稱，或 CONSTRAINT、PRIMARY KEY、INDEX 這些字，
    /// 見 <see cref="SqlKeywordPosition.ColumnDefinition"/>；名稱之後是型別。
    /// 只認 <c>CREATE</c> 緊接 <c>TABLE</c> 的症狀是 <c>CREATE EXTERNAL TABLE</c> 的資料行之後列不出型別。
    /// </remarks>
    private bool OpensColumnDefinitions(int open)
    {
        if (open < 1)
        {
            return false;
        }

        if (tokens[open - 1].IsKeyword("TABLE"))
        {
            return open >= 2 &&
                (tokens[open - 2].Kind == SqlTokenKind.Variable || tokens[open - 2].IsKeyword("AS") ||
                 tokens[open - 2].IsKeyword("RETURNS"));
        }

        if (tokens[open - 1].IsKeyword("WITH"))
        {
            return open >= 2 && tokens[open - 2].IsPunctuation(")") &&
                SqlTokenNavigator.FindOpeningParenthesis(tokens, open - 2) is var call and >= 1 &&
                tokens[call - 1].Kind == SqlTokenKind.Identifier &&
                SqlFunctionCatalog.IsRowsetFunction(tokens[call - 1].Value);
        }

        if (tokens[open - 1].Kind != SqlTokenKind.Identifier)
        {
            return false;
        }

        var start = SqlTokenNavigator.SkipQualifiedNameBackward(tokens, open - 1);

        if (start < 2)
        {
            return false;
        }

        if (tokens[start - 1].IsKeyword("BULK") && tokens[start - 2].IsKeyword("INSERT"))
        {
            return true;
        }

        return FindCreatedKind(start - 1, endsAt: true) is { } kind &&
            string.Equals(kind.Words[kind.Words.Length - 1], "TABLE", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 游標落在 <c>ALTER TABLE</c> 的三個位置之一。
    /// </summary>
    /// <remarks>
    /// 這三處以前一律回 <see cref="SqlKeywordPosition.Any"/>，代價是整份關鍵字目錄與
    /// 所有片段全部進場——使用者在 <c>ADD </c> 之後看到的是整個資料庫，而文法上
    /// 對的只有九個字。
    ///
    /// 認的是「往回正好是 <c>ALTER TABLE</c> 加一個名稱單位」，緊鄰的形狀走不出這一句，
    /// 不必再問語句的界線。
    ///
    /// <c>ADD COLUMN</c> 不必判——T-SQL 沒有這種寫法，<c>COLUMN</c> 只跟在
    /// <c>ALTER</c> 與 <c>DROP</c> 後面。
    /// </remarks>
    private bool TryResolveAlterTable(
        int last,
        out SqlKeywordPosition position)
    {
        if (tokens[last].IsKeyword("ADD"))
        {
            position = SqlKeywordPosition.AlterTableAdd;
            return IsAlterTableTarget(last - 1);
        }

        if (tokens[last].IsKeyword("COLUMN"))
        {
            position = SqlKeywordPosition.AlterTableColumn;
            return last >= 1
                && (tokens[last - 1].IsKeyword("ALTER") || tokens[last - 1].IsKeyword("DROP"))
                && IsAlterTableTarget(last - 2);
        }

        position = SqlKeywordPosition.AlterTableAction;
        return IsAlterTableTarget(last);
    }

    /// <summary>
    /// <paramref name="comma"/> 是 <c>ALTER TABLE t ADD</c> 清單裡的逗號：同一層往回、走出這一句之前先碰到那個 ADD。
    /// </summary>
    /// <remarks>
    /// 途中的括號整組跳過（<c>CHECK (a > 0)</c>、<c>DEFAULT (0)</c>）；沒關上的左括號表示逗號在別的清單裡。
    /// </remarks>
    private bool ContinuesAlterTableAdd(int comma)
    {
        for (var index = comma - 1; index >= 2; index--)
        {
            var token = tokens[index];

            if (token.IsPunctuation(")"))
            {
                index = SqlTokenNavigator.FindOpeningParenthesis(tokens, index);

                if (index < 0)
                {
                    return false;
                }

                continue;
            }

            if (token.IsPunctuation("(") || token.IsPunctuation(";"))
            {
                return false;
            }

            if (token.IsKeyword("ADD"))
            {
                return IsAlterTableTarget(index - 1);
            }

            if (IsStatementHead(index))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary><paramref name="last"/> 是 <c>ALTER TABLE</c> 目標名稱的最後一個詞元。</summary>
    private bool IsAlterTableTarget(int last)
    {
        if (last < 2 || tokens[last].Kind != SqlTokenKind.Identifier)
        {
            return false;
        }

        var start = SqlTokenNavigator.SkipQualifiedNameBackward(tokens, last);

        return start >= 2
            && tokens[start - 1].IsKeyword("TABLE")
            && tokens[start - 2].IsKeyword("ALTER");
    }

    /// <summary>
    /// <paramref name="asIndex"/> 的 <c>AS</c> 結束了程序、函式、觸發程序或檢視的標頭，
    /// 後面是主體：一句的開頭。
    /// </summary>
    /// <remarks>
    /// 少了這一條，主體的開頭判不出位置：清單是整份目錄，而 <c>SET NOCOUNT </c> 這種
    /// 子句片語只能以「可能」的身分加字，不能換掉整份清單（見 <see cref="SqlClausePhraseMatch"/>）。
    ///
    /// 這一句（<see cref="FindStatementStart"/>）要以 CREATE、ALTER 或 CREATE OR ALTER 接模組種類開頭。
    /// 標頭裡的 AS 只有 <c>EXECUTE AS</c> 與參數的 <c>@a AS int</c>；主體裡的 AS 屬於主體那一句，
    /// 走不回 CREATE。
    /// </remarks>
    private bool OpensModuleBody(int asIndex)
    {
        if (BelongsToModuleHeader(asIndex))
        {
            return false;
        }

        var start = FindStatementStart(asIndex - 1);

        if (start >= asIndex || !(tokens[start].IsKeyword("CREATE") || tokens[start].IsKeyword("ALTER")))
        {
            return false;
        }

        var kind = start + 1;

        if (tokens[start].IsKeyword("CREATE") &&
            kind + 1 < asIndex &&
            tokens[kind].IsKeyword("OR") &&
            tokens[kind + 1].IsKeyword("ALTER"))
        {
            kind += 2;
        }

        return kind < asIndex &&
            tokens[kind].Kind == SqlTokenKind.Identifier &&
            !tokens[kind].IsQuoted &&
            ModuleKinds.Contains(tokens[kind].Value);
    }

    /// <summary>這個 AS 是標頭本身的一部分：<c>EXECUTE AS</c> 或參數的 <c>@a AS int</c>。</summary>
    private bool BelongsToModuleHeader(int asIndex)
    {
        if (asIndex < 1)
        {
            return false;
        }

        var previous = tokens[asIndex - 1];

        return previous.Kind == SqlTokenKind.Variable ||
            previous.IsKeyword("EXECUTE") ||
            previous.IsKeyword("EXEC");
    }
}
