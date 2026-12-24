using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using SqlAssist.Core.Parsing;
using SqlAssist.Core.Scripting;

namespace SqlAssist.Core.Statements;

/// <summary>
/// 把模組的參數排成一整句具名傳值的 <c>EXEC</c>。
/// </summary>
/// <remarks>
/// 續行對齊到第一個參數所在的欄，而不是固定縮排幾格。代價是名稱長的模組會把整段推向
/// 右邊——<c>EXEC dbo.usp_LoanDetail_ReadOverdueByBranch </c> 一開始就吃掉四十幾欄，
/// 再加上參數與註解很容易越過一般的行寬。換來的是每一列的 <c>@</c> 對齊在同一欄，
/// 掃過去就知道有幾個參數、少填了哪一個。
/// </remarks>
public static class SqlProcedureCallText
{
    /// <summary>
    /// 組出 <c>EXEC 名稱 @參數 = 值, …</c>，只收變數的參數在前面補上 <c>DECLARE</c>。
    /// </summary>
    /// <param name="call">名稱之前那一段，見 <see cref="ReadCall"/>。</param>
    /// <param name="qualifiedName">已經加好結構描述與方括號的模組名稱。</param>
    /// <param name="parameters">參數，順序就是輸出順序。</param>
    /// <param name="indent">第二行起每一行的前導文字，通常是 <c>EXEC</c> 那一行的縮排。</param>
    /// <param name="newLine">緩衝區使用的換行字元。</param>
    /// <param name="caretOffset">回傳結果字串中第一個參數的值的位置。</param>
    [Localizable(false)]
    public static string Build(
        string call,
        string qualifiedName,
        IReadOnlyList<SqlStatementParameter> parameters,
        string indent,
        string newLine,
        out int caretOffset)
    {
        if (string.IsNullOrEmpty(call))
        {
            throw new ArgumentException("EXEC 關鍵字不可為空。", nameof(call));
        }

        if (string.IsNullOrEmpty(qualifiedName))
        {
            throw new ArgumentException("模組名稱不可為空。", nameof(qualifiedName));
        }

        if (parameters is null)
        {
            throw new ArgumentNullException(nameof(parameters));
        }

        if (parameters.Count == 0)
        {
            throw new ArgumentException("沒有參數就不必展開。", nameof(parameters));
        }

        indent ??= string.Empty;
        newLine = string.IsNullOrEmpty(newLine) ? "\r\n" : newLine;

        var assignments = new string[parameters.Count];
        var widest = 0;

        for (var index = 0; index < parameters.Count; index++)
        {
            assignments[index] = Assignment(parameters[index]);
            var width = assignments[index].Length + (index == parameters.Count - 1 ? 0 : 1);

            if (width > widest)
            {
                widest = width;
            }
        }

        var builder = new StringBuilder();

        // OUTPUT 與資料表值參數傳的必須是變數。少了這幾行 DECLARE，
        // 展開出來的東西連編譯都過不了——那比什麼都不做糟糕。
        // 使用者已經宣告過同名變數時會撞名，但那是一個當場看得見的編譯錯誤。
        AppendDeclarations(builder, parameters, indent, newLine);

        builder.Append(call).Append(' ').Append(qualifiedName).Append(' ');

        // 只補「EXEC 名稱 」那一段的寬度：行首的縮排由下面的 Append(indent) 原樣重複，
        // 縮排裡有定位字元時才不會因為一個定位字元只算一個字元而歪掉。
        var continuation = new string(' ', call.Length + 1 + qualifiedName.Length + 1);

        for (var index = 0; index < parameters.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(continuation);
            }

            var assignment = assignments[index] + (index == parameters.Count - 1 ? string.Empty : ",");
            builder.Append(assignment);
            builder.Append(' ', widest - assignment.Length + 1);
            SqlScriptComment.AppendTrailing(builder, Comment(parameters[index]));

            if (index != parameters.Count - 1)
            {
                builder.Append(newLine).Append(indent);
            }
        }

        caretOffset = CaretOffset(call, qualifiedName, parameters, indent, newLine);
        return builder.ToString();
    }

    /// <summary>
    /// 使用者在模組名稱之前寫的那一段：<c>EXEC</c>、<c>EXECUTE</c>，接回傳值的連同 <c>@rc =</c>。
    /// </summary>
    /// <remarks>
    /// 統一改寫成 <c>EXEC</c> 也是合法的 T-SQL，但那是使用者沒有要求的改動；大小寫同樣不動，
    /// 關鍵字要不要大寫由另一個功能決定。中間的空白收成一格：後面每一列都對齊到這一段的寬度。
    /// </remarks>
    /// <param name="statement">從 <c>EXEC</c> 開始的整句。</param>
    [Localizable(false)]
    public static string ReadCall(string statement)
    {
        var tokens = SqlTokenizer.Tokenize(statement);

        if (tokens.Count == 0 || tokens[0].Kind != SqlTokenKind.Identifier)
        {
            return "EXEC";
        }

        var parts = new string[SqlTokenNavigator.SkipReturnStatus(tokens, 1)];

        for (var index = 0; index < parts.Length; index++)
        {
            parts[index] = tokens[index].Text;
        }

        return string.Join(" ", parts);
    }

    /// <remarks>
    /// 第一個參數的值就在 <c>EXEC 名稱 @參數 = </c> 之後，而前面可能還有幾行 DECLARE。
    /// 這裡重算一次而不是在迴圈裡記，是因為 DECLARE 那一段的長度只有這裡算得準。
    /// </remarks>
    private static int CaretOffset(
        string call,
        string qualifiedName,
        IReadOnlyList<SqlStatementParameter> parameters,
        string indent,
        string newLine)
    {
        var declarations = new StringBuilder();
        AppendDeclarations(declarations, parameters, indent, newLine);

        return declarations.Length
            + call.Length + 1
            + qualifiedName.Length + 1
            + parameters[0].Name.Length
            + " = ".Length;
    }

    private static void AppendDeclarations(
        StringBuilder builder,
        IReadOnlyList<SqlStatementParameter> parameters,
        string indent,
        string newLine)
    {
        foreach (var parameter in parameters)
        {
            if (!parameter.TakesVariable)
            {
                continue;
            }

            builder
                .Append("DECLARE ").Append(parameter.Name).Append(' ').Append(parameter.DataType).Append(';')
                .Append(newLine).Append(indent);
        }
    }

    /// <summary>只收變數的參數傳同名的變數，其餘依型別給預留字面值。</summary>
    private static string Assignment(SqlStatementParameter parameter)
    {
        var value = parameter.TakesVariable ? parameter.Name : SqlLiteralDefaults.ForType(parameter.DataType);
        return $"{parameter.Name} = {value}{(parameter.IsOutput ? " OUTPUT" : string.Empty)}";
    }

    /// <remarks>
    /// OUTPUT 不寫進註解——那個字已經在左邊的程式碼裡了。「選擇性」則沒有別的地方看得到，
    /// 而它正是使用者要決定「這一列能不能整列刪掉」的依據。
    /// </remarks>
    private static string Comment(SqlStatementParameter parameter)
    {
        return parameter.IsOptional
            ? StatementText.ProcedureParameterOptional(parameter.DataType)
            : parameter.DataType;
    }
}
