using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SqlAssist.Core.Matching;
using SqlAssist.Ssms22.UI;
using TextStyle = SqlAssist.Ssms22.Preview.SqlPreviewGrid.TextStyle;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 一個預覽裡全部的資料格共用的狀態：換行、字級與搜尋字。
/// </summary>
/// <remarks>
/// 每一張都由這裡建立，改一次套到全部；之後才長出來的對照表照目前的狀態建，
/// 不必由呼叫端記得補一次。
/// </remarks>
internal sealed class SqlStructureGrids
{
    /// <summary>自由文字換行時最多幾行；再多，一列就把其他列都擠出畫面。全文在 Tooltip。</summary>
    private const int MaximumLines = 4;

    /// <summary>抬頭的說明最多幾行；全文在 Tooltip。</summary>
    private const int MaximumDetailLines = 2;

    /// <summary>一格最多排幾個字；四行的格子在很寬的視窗裡也放不到這麼多。</summary>
    private const int MaximumCellLength = 1000;

    private readonly Func<ContextMenu> _createMenu;
    private readonly List<SqlPreviewGrid> _all = new();
    private readonly SqlTextWidth _textWidth = new(SqlAssistChrome.InterfaceFont);
    private readonly ResourceDictionary _styles = new();

    private SqlAssistChrome.Metrics _metrics = SqlAssistChrome.DefaultMetrics;
    private Style _headerStyle = SqlAssistChrome.CreateColumnHeaderStyle(SqlAssistChrome.DefaultMetrics);
    private TextMatcher? _matcher;
    private bool _wrap = true;

    public SqlStructureGrids(Func<ContextMenu> createMenu)
    {
        _createMenu = createMenu;
        UpdateStyles();
    }

    public SqlPreviewGrid Create(params SqlPreviewColumn[] columns)
    {
        var grid = new SqlPreviewGrid(_styles, _textWidth, _createMenu());
        grid.SetMetrics(_metrics, _headerStyle);
        grid.SetMatcher(_matcher);
        grid.SetColumns(columns);
        _all.Add(grid);
        return grid;
    }

    /// <summary>換行開關：自由文字欄折成多行、列高跟著內容長。選取、捲動位置與收起的空欄都留著。</summary>
    public void SetWrap(bool wrap)
    {
        if (_wrap == wrap) return;

        _wrap = wrap;
        UpdateStyles();
    }

    /// <summary>搜尋字；每一張資料格只留符合的列。</summary>
    public void SetMatcher(TextMatcher? matcher)
    {
        _matcher = matcher;
        foreach (var grid in _all) grid.SetMatcher(matcher);
    }

    public void SetMetrics(SqlAssistChrome.Metrics metrics)
    {
        _metrics = metrics;
        _headerStyle = SqlAssistChrome.CreateColumnHeaderStyle(metrics);
        UpdateStyles();
        foreach (var grid in _all) grid.SetMetrics(metrics, _headerStyle);
    }

    private void UpdateStyles()
    {
        var line = CreateCellStyle(new Thickness(10, 0, 10, 0), MaximumCellLength);
        SqlAssistChrome.LimitLines(line, _metrics.Body, 1);
        _styles[TextStyle.Line] = line;

        if (_wrap)
        {
            // 一格可能好幾行；上下留一點距離，列與列之間才分得開。
            var paragraph = CreateCellStyle(new Thickness(10, 3, 10, 3), MaximumCellLength);
            SqlAssistChrome.LimitLines(paragraph, _metrics.Body, MaximumLines);
            _styles[TextStyle.FreeText] = paragraph;
        }
        else
        {
            _styles[TextStyle.FreeText] = line;
        }

        var full = CreateCellStyle(new Thickness(10, 3, 10, 3), maximumLength: 0);
        full.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        full.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.None));
        _styles[TextStyle.Full] = full;

        var detail = new Style(typeof(TextBlock));
        detail.Setters.Add(ThemeResourceSet.Setter(TextBlock.ForegroundProperty, ThemeBrush.DimForeground));
        SqlAssistChrome.LimitLines(detail, _metrics.ColumnHeader, MaximumDetailLines);
        _styles[TextStyle.Detail] = detail;
    }

    /// <summary>
    /// 以共用的儲存格樣式為底（內距、垂直置中），換上可折行的 Tooltip。
    /// </summary>
    /// <remarks>
    /// Tooltip 讀 <see cref="SqlHighlightText.SourceText"/> 而不是 <see cref="TextBlock.Text"/>：
    /// 高亮是用 Run 組起來的，截斷過的也不是完整的一格。
    /// </remarks>
    private static Style CreateCellStyle(Thickness margin, int maximumLength)
    {
        var style = new Style(typeof(SqlHighlightText), SqlAssistChrome.CreateCellTextStyle());
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, margin));
        style.Setters.Add(new Setter(SqlHighlightText.MaximumLengthProperty, maximumLength));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,
            SqlAssistChrome.CreateTextToolTip(nameof(SqlHighlightText.SourceText))));

        // 空的一格不該浮出一個空框。
        var empty = new Trigger { Property = SqlHighlightText.SourceTextProperty, Value = "" };
        empty.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, null));
        style.Triggers.Add(empty);
        return style;
    }
}
