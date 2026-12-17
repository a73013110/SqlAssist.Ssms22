using System;
using System.Collections.Generic;

namespace SqlAssist.Core.Connections;

/// <summary>由文件視窗的標題找出 SSMS 用來認那個查詢視窗的識別。</summary>
/// <remarks>
/// SSMS 的識別是查詢視窗建立時的文件名稱，另存新檔之後不會跟著換，所以不能拿文件現在的名稱去問。
/// SSMS 公開的介面裡，視窗與識別之間唯一的對照是它自己列出的「視窗標題＋識別」。
/// </remarks>
public static class SqlEditorMonikers
{
    /// <returns>沒有或不只一個查詢視窗用這個標題時是 null：同名的兩個視窗分不出是哪一個，猜錯就把顏色給了別人。</returns>
    public static string? ByCaption(IEnumerable<(string caption, string moniker)>? editors, string caption)
    {
        if (editors is null) return null;

        string? found = null;

        foreach (var editor in editors)
        {
            if (!string.Equals(editor.caption, caption, StringComparison.Ordinal)) continue;
            if (found is not null) return null;

            found = editor.moniker;
        }

        return found;
    }
}
