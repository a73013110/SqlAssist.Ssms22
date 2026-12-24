using System.Text;

namespace SqlAssist.Core.Scripting;

/// <summary>將外部文字完整留在行註解內，不讓名稱或運算式中的換行變成可執行 SQL。</summary>
/// <remarks>
/// 識別字包上方括號之後可以含換行，所以「名稱寫進註解」的每一處都走這裡：少走一處，
/// 那個名稱第二行起的內容就會在使用者按下執行時真的跑一次。
/// </remarks>
public static class SqlScriptComment
{
    private const string Prefix = "-- ";

    /// <summary>整行的註解；文字有幾行就寫幾行註解。</summary>
    public static void AppendLine(StringBuilder builder, string text, string newLine)
    {
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '\r' && text[index] != '\n')
            {
                continue;
            }

            builder.Append(Prefix).Append(text, start, index - start).Append(newLine);
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
            {
                index++;
            }
            start = index + 1;
        }

        builder.Append(Prefix).Append(text, start, text.Length - start).Append(newLine);
    }

    /// <summary>接在程式碼後面的行尾註解，不含換行；文字裡的換行收成空白，那一列才不會斷成兩列。</summary>
    public static StringBuilder AppendTrailing(StringBuilder builder, string text)
    {
        builder.Append(Prefix);

        foreach (var character in text)
        {
            builder.Append(character is '\r' or '\n' ? ' ' : character);
        }

        return builder;
    }
}
