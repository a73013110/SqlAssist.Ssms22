using System.ComponentModel;
using System.Text;
using SqlAssist.Core.Scripting;

namespace SqlAssist.Core.Tabular;

/// <summary>把任意文字放進 Markdown 表格的一格或標題，渲染出來仍是原本那幾個字。</summary>
/// <remarks>
/// 直線與換行會拆掉表格；其他幾個不會拆，但會讓內容悄悄變樣：<c>&lt;b&gt;</c> 整個消失、
/// <c>\\srv\share</c> 少一條反斜線、<c>[dbo].[fn](1)</c> 變成連結、<c>*NULL*</c> 變成斜體。
/// 只跳脫會被當成標記的那些位置：這段文字有一半的時間是直接看原始碼的，
/// <c>Loan_Id</c> 這種名稱不該長滿反斜線。
/// </remarks>
[Localizable(false)]
public static class MarkdownText
{
    /// <summary>一格的內容；換行換成表格裡到處都認得的 <c>&lt;br&gt;</c>。</summary>
    public static string Cell(string? text) => LineBreaks.Unify(Escape(text), "<br>");

    /// <summary>行內程式碼；裡面除了直線以外的標記本來就不作用，換行沒有寫法，換成空白。</summary>
    public static string Code(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        var body = LineBreaks.Unify(text!.Replace("|", "\\|"), " ");
        return body.IndexOf('`') >= 0 ? "`` " + body + " ``" : "`" + body + "`";
    }

    /// <summary>會被當成標記的字元前面加反斜線；沒有的話回傳原來那一份。</summary>
    public static string Escape(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        StringBuilder? escaped = null;
        var copied = 0;

        for (var index = 0; index < text!.Length; index++)
        {
            if (!IsMarkup(text, index)) continue;

            escaped ??= new StringBuilder(text.Length + 8);
            escaped.Append(text, copied, index - copied).Append('\\');
            copied = index;
        }

        return escaped is null ? text : escaped.Append(text, copied, text.Length - copied).ToString();
    }

    private static bool IsMarkup(string text, int index)
    {
        var next = index + 1 < text.Length ? text[index + 1] : '\0';

        switch (text[index])
        {
            case '|':
            case '*':
            case '`':
            case '~':
                return true;

            // 反斜線只有在標點之前才會被吃掉；C:\Loan 不必動。
            case '\\':
                return next < 0x80 && (char.IsPunctuation(next) || char.IsSymbol(next));

            case '<':
                return char.IsLetter(next) || next is '/' or '!' or '?';

            case '&':
                return char.IsLetter(next) || next == '#';

            case ']':
                return next == '(';

            // 夾在字裡的底線不是強調。
            case '_':
                return index == 0 || !char.IsLetterOrDigit(text[index - 1]) || !char.IsLetterOrDigit(next);

            default:
                return false;
        }
    }
}
