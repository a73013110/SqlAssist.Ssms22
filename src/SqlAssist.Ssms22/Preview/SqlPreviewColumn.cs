using System;
using System.Windows;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 預覽資料格的一欄。
/// </summary>
/// <remarks>
/// 只有欄自己知道的事寫在宣告裡，不散在建立資料格的迴圈裡：
///
/// 自由文字欄（說明、運算式、篩選條件、條件約束定義）不能讓一段兩百字的說明把它
/// 後面的每一欄都推出視窗外。每張表最長的那一欄吃剩餘寬度（<see cref="Fill"/>），
/// 其餘自由文字欄設寬度上限；只設上限的那一版在寬視窗裡照樣把說明截斷，而右邊
/// 明明還空著一大片。名稱與型別不設上限——那幾欄本來就短。
///
/// 有些欄整張表都是空的（沒有計算資料行、沒有掛說明、沒有篩選索引）。那一欄
/// 仍佔著標題與內距而一個字都沒有，所以整欄收掉。
/// </remarks>
internal sealed class SqlPreviewColumn
{
    /// <summary>自由文字欄的寬度上限，以預設預覽寬度（620）估的；使用者照樣可以再拖寬。</summary>
    public const double TextWidth = 260;

    public SqlPreviewColumn(string header, string path, double maximumWidth = 0, bool optional = false, bool fill = false)
    {
        Header = header;
        Path = path;
        MaximumWidth = maximumWidth;
        Optional = optional;
        Fill = fill;
    }

    public string Header { get; }

    /// <summary>儲存格繫結的屬性；複製、排序與空欄判斷讀的也是它。</summary>
    public string Path { get; }

    /// <summary>0 代表不設上限。</summary>
    public double MaximumWidth { get; }

    /// <summary>這一次的資料裡整欄都是空的時候收掉。</summary>
    public bool Optional { get; }

    /// <summary>吃剩餘寬度；一張表只給最長的那一欄。</summary>
    public bool Fill { get; }

    /// <summary>抬頭上除了名稱還要寫的字；null 代表只有名稱。</summary>
    public SqlGridHeader? Caption { get; init; }

    /// <summary>
    /// 複製、搜尋與空欄判斷讀的文字；null 代表照 <see cref="Path"/> 讀資料列的屬性。
    /// </summary>
    /// <remarks>欄數由資料決定時，資料列上沒有對應的屬性可以讀。</remarks>
    public Func<object, string?>? Read { get; init; }

    /// <summary>這個路徑為真的那一格畫成淡色：寫著字，但那不是資料。</summary>
    public string? DimPath { get; init; }

    /// <summary>不管換行開關，這一欄一律整段折行、不限行數；一格就是一份要讀完的內容。</summary>
    public bool ShowsFullText { get; init; }

    /// <summary>
    /// 不是文字的欄照字級建自己的儲存格，例如把旗標畫成一列膠囊；<see cref="Path"/> 仍要指向同一格的純文字。
    /// </summary>
    public Func<SqlAssistChrome.Metrics, DataTemplate>? Template { get; init; }

    /// <summary>會長到讀不完的那幾欄；換行開關只作用在它們身上。</summary>
    /// <remarks>名稱與型別不跟著換行——那幾欄折起來只會讓一列變成三行而讀不出是同一列。</remarks>
    public bool IsFreeText => Fill || MaximumWidth > 0;

    public static implicit operator SqlPreviewColumn((string Header, string Path) column) =>
        new(column.Header, column.Path);
}
