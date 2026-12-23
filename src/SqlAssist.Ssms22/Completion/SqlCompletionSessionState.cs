using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using SqlAssist.Core.Completion;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Parsing;

namespace SqlAssist.Ssms22.Completion;

/// <summary>
/// 建立這一份建議清單時就定案、之後的排名、提交與預覽還要用的答案；掛在 session 上。
/// </summary>
/// <remarks>
/// 排名器與提交管理員是所有編輯器共用的<b>一個</b>實例，存不了任何一個 session 的狀態，
/// 而它們拿得到的只有 session。每一項各掛一個字串鍵的那一版少讀寫其中一個不會有任何錯誤，
/// 只會安靜地用預設值；整份一次換掉，清單換了就不會留下上一份的答案。
/// </remarks>
internal sealed class SqlCompletionSessionState
{
    public SqlCompletionSessionState(SqlCompletionSlot slot, SqlStatementCandidates statements, bool softSelection)
    {
        Slot = slot;
        Statements = statements;
        SoftSelection = softSelection;
    }

    /// <summary>這份清單那一格的分類。</summary>
    /// <remarks>
    /// 軟硬選要隨使用者打的字換：空前綴軟選、打了字硬選，可能是名字的那一格一直軟選
    /// （<see cref="SqlCompletionPolicy.UsesSoftSelection(SqlCompletionSlot, string)"/>）。
    /// </remarks>
    public SqlCompletionSlot Slot { get; }

    /// <summary>
    /// 這一份清單的關鍵字候選要接在哪一段文字之後判斷是不是語句；清單建立時才知道正在打的字從哪裡開始。
    /// </summary>
    public SqlStatementCandidates Statements { get; }

    /// <summary>目前交給平台的是不是軟選；只在它該換邊時才送選取提示。</summary>
    public bool SoftSelection { get; set; }

    /// <summary>中繼資料認出的限定字最左邊那一段落在哪一格；沒有限定字時為 null。</summary>
    /// <remarks>
    /// 只看文字時 <c>dbo.</c>、<c>LibArchive.</c> 與 <c>LibMirror.</c> 是同一個形狀，
    /// 認出來要問這條連線上的三份名單，而提交在按鍵路徑上，不能再問一次；
    /// 由 <see cref="SqlObjectPath.TryRealign"/> 照同一個方法挪回去。
    /// </remarks>
    public SqlQualifierSlot? QualifierSlot { get; init; }

    /// <summary>原生 Snippet 欄位裡樣板填的預設值；不在欄位裡時為 null。</summary>
    /// <remarks>
    /// 排名器讀它判斷「整格還不是使用者打的字」。它自己比對當下的文字，
    /// 因此使用者一打字就自動失效，不必在這裡跟著更新。
    /// </remarks>
    public string? FieldDefault { get; init; }

    /// <summary>分類篩選列；只有一類或設定關掉時為 null。</summary>
    /// <remarks>
    /// 按鈕的數字照這份清單的畫面位置編，排名器要拿同一組實體才認得平台交回來的是哪一顆。
    /// </remarks>
    public SqlCompletionFilterBar? FilterBar { get; init; }

    /// <summary>這個 session 的狀態；清單不是 SqlAssist 建立的時候為 null。</summary>
    public static SqlCompletionSessionState? Of(IAsyncCompletionSession session) =>
        session.Properties.TryGetProperty<SqlCompletionSessionState>(typeof(SqlCompletionSessionState), out var state)
            ? state
            : null;

    /// <summary>掛上這一份；清單重建時換掉上一份。</summary>
    public void Attach(IAsyncCompletionSession session) =>
        session.Properties[typeof(SqlCompletionSessionState)] = this;
}
