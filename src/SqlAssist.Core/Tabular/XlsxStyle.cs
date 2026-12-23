namespace SqlAssist.Core.Tabular;

/// <summary>
/// 儲存格的外觀；一份活頁簿只有這幾種，樣式表照這個順序寫。
/// </summary>
/// <remarks>
/// 表身的幾種（文字、連結、數字、置中、等寬、序號）不畫框線：列與列靠 <see cref="XlsxSheet.SetBanding"/>
/// 隔列的淡底分開，框線只剩表頭下緣那一條。表身以外的（標題、脈絡、說明、導覽）不算進欄寬與列高的估算。
/// </remarks>
public enum XlsxStyle
{
    /// <summary>表身的一般文字：垂直置中、換行、左邊內縮一格。</summary>
    Text,

    /// <summary>每一頁最上面那一行：半粗、大字。</summary>
    Title,

    /// <summary>淡色的一行脈絡（範圍、筆數、時間）；不換行，長了往右邊的空格延伸。</summary>
    Dim,

    /// <summary>表頭：半粗、下緣一條深色細線，靠左內縮。</summary>
    Header,

    /// <summary>表身裡跳到另一頁的連結：連結色，不加底線。</summary>
    Link,

    /// <summary>整數，千分位，置中——表頭右側是篩選鈕，靠右的數字會與它擠在一起。</summary>
    Number,

    /// <summary>置中的記號（✓、鍵）。</summary>
    Center,

    /// <summary>等寬字：型別、預設值與計算式這些照抄 SQL 的內容。</summary>
    Code,

    /// <summary>不換行的一般文字：標題下那一行說明，長了往右邊的空格延伸，不被第一欄的欄寬折成一條。</summary>
    Plain,

    /// <summary>序號：最淡的灰、置中；是列的位置，不是資料，不該搶眼。</summary>
    Ordinal,

    /// <summary>表外的導覽連結（每一頁左上角的「← 總覽」）：連結色。</summary>
    Navigation,

    /// <summary>置中的表頭：放在序號、記號與數字這幾欄上，與底下的值對齊。</summary>
    HeaderCenter
}

/// <summary>各種外觀在估算欄寬與列高時的角色。</summary>
internal static class XlsxStyles
{
    /// <summary>表格裡的格子；標題、脈絡、說明與導覽往右延伸，不撐欄寬。</summary>
    public static bool InTable(XlsxStyle style) =>
        style is not (XlsxStyle.Title or XlsxStyle.Dim or XlsxStyle.Plain or XlsxStyle.Navigation);

    /// <summary>會換行的那幾種；列高照它們估。</summary>
    public static bool Wraps(XlsxStyle style) => style is XlsxStyle.Text or XlsxStyle.Code;

    /// <summary>左邊內縮一格的那幾種；估寬時多算那一格。</summary>
    public static bool Indents(XlsxStyle style) =>
        style is XlsxStyle.Text or XlsxStyle.Code or XlsxStyle.Header or XlsxStyle.Link;
}
