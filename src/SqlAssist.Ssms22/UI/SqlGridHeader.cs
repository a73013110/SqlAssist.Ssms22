namespace SqlAssist.Ssms22.UI;

/// <summary>名稱之外還帶一行說明的欄位抬頭。</summary>
/// <remarks>是資料不是控制項：複製與朗讀拿抬頭的 <see cref="ToString"/>，那就是名稱。</remarks>
internal sealed class SqlGridHeader
{
    public SqlGridHeader(string name, string? detail, string toolTip)
    {
        Name = name;
        Detail = detail;
        ToolTip = toolTip;
    }

    public string Name { get; }

    /// <summary>名稱下面那一行淡色字；null 不留那一行，空字串留著，讓同一列的名稱對齊。</summary>
    public string? Detail { get; }

    public string ToolTip { get; }

    public override string ToString() => Name;
}
