using System.Text;

namespace SqlAssist.Core.Scripting;

/// <summary>CRLF、LF 與單獨的 CR 都算一個換行；換行怎麼認只寫在這裡。</summary>
/// <remarks>
/// 資料庫裡存的定義、作業步驟與片段檔用哪一種換行全看當初是誰存的，而目的地只有一種。
/// 混合換行不會報錯，只會讓那份指令碼存檔之後的第一次 diff 整段變紅。
/// </remarks>
public static class LineBreaks
{
    /// <summary>收成一段顯示時，標在換行位置上的那個字。</summary>
    public const char Mark = '\u21B5';

    private static readonly string[] Any = { "\r\n", "\n", "\r" };

    /// <summary>把整份文字的換行換成 <paramref name="lineBreak"/>；本來就一致時回傳原來那一份。</summary>
    /// <remarks>
    /// 先掃一遍再決定要不要重建：多數文字本來就跟目的地一致，而模組定義動輒數萬行，
    /// 白白複製一份是使用者按下按鍵之後要等的時間。
    /// </remarks>
    public static string Unify(string? text, string lineBreak)
    {
        if (text is null || text.Length == 0)
        {
            return string.Empty;
        }

        var start = FindMismatch(text, lineBreak);

        if (start < 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length + 16).Append(text, 0, start);

        for (var index = start; index < text.Length; index++)
        {
            var length = LengthAt(text, index);

            if (length == 0)
            {
                builder.Append(text[index]);
                continue;
            }

            builder.Append(lineBreak);
            index += length - 1;
        }

        return builder.ToString();
    }

    /// <summary>切成一行一行；以換行結尾時最後會多一個空字串。</summary>
    public static string[] Split(string text) => text.Split(Any, System.StringSplitOptions.None);

    /// <summary>
    /// 收成一段：每個換行換成看得見的 <see cref="Mark"/>；沒有換行時回傳原來那一份。
    /// </summary>
    /// <remarks>
    /// 長度不變（CRLF 是一個空白加記號），對著原文算出來的位置照樣用得上。
    /// 只換成空白的話，看的人不知道那裡本來分了行。
    /// </remarks>
    public static string MarkAll(string text)
    {
        char[]? characters = null;

        for (var index = 0; index < text.Length; index++)
        {
            var length = LengthAt(text, index);

            if (length == 0)
            {
                continue;
            }

            characters ??= text.ToCharArray();

            if (length == 2)
            {
                characters[index++] = ' ';
            }

            characters[index] = Mark;
        }

        return characters is null ? text : new string(characters);
    }

    /// <summary>第一個與 <paramref name="lineBreak"/> 不同的換行；全部一致時是 -1。</summary>
    private static int FindMismatch(string text, string lineBreak)
    {
        for (var index = 0; index < text.Length; index++)
        {
            var length = LengthAt(text, index);

            if (length == 0)
            {
                continue;
            }

            if (length != lineBreak.Length || string.CompareOrdinal(text, index, lineBreak, 0, length) != 0)
            {
                return index;
            }

            index += length - 1;
        }

        return -1;
    }

    /// <summary>這個位置上的換行有幾個字元；不是換行時是 0。</summary>
    private static int LengthAt(string text, int index) => text[index] switch
    {
        '\n' => 1,
        '\r' => index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1,
        _ => 0
    };
}
