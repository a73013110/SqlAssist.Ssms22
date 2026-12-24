using System;
using System.Windows.Controls;

namespace SqlAssist.Ssms22.UI;

/// <summary>自己知道怎麼讀出純文字的欄位；<see cref="SqlDataGridText"/> 遇到它就不走屬性名稱。</summary>
/// <remarks>
/// 欄數由資料決定的資料格，資料列上沒有一欄一個的屬性可以反射；把讀法寫在欄位上，
/// 複製、搜尋與空欄判斷就不必認得那一種資料列。
/// </remarks>
internal sealed class SqlReaderColumn : DataGridTemplateColumn
{
    public SqlReaderColumn(Func<object, string?> read) => Read = read ?? throw new ArgumentNullException(nameof(read));

    public Func<object, string?> Read { get; }
}
