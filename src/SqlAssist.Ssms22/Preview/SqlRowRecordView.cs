using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SqlAssist.Core.Localization;
using SqlAssist.Metadata.Sampling;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 直式的單筆檢視：一欄一列，值整段折行。
/// </summary>
/// <remarks>
/// 一百多欄的表橫著看，一次只看得到七八欄，而且看不出那一格是哪一欄；看「一筆完整的資料長怎樣」
/// 要的是直的。換上一筆下一筆時捲動位置不動，同一欄才比得起來。
/// </remarks>
internal sealed class SqlRowRecordView : DockPanel
{
    /// <summary>單筆檢視的一列：樣本裡的一欄，以及眼前這一筆在那一欄的值。</summary>
    internal sealed class Field : INotifyPropertyChanged
    {
        private SqlRowSampleItem _item;

        public Field(SqlRowSampleColumn column, int index, SqlRowSampleItem item)
        {
            Index = index;
            Name = column.Name;
            Description = column.Column.Description;
            _item = item;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>在樣本裡是第幾欄。</summary>
        public int Index { get; }

        public string Name { get; }

        public string? Description { get; }

        public string Text => _item[Index].Text;

        public bool IsNull => _item[Index].IsNull;

        public SqlRowSampleItem Item
        {
            get => _item;
            set
            {
                _item = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            }
        }
    }

    private readonly SqlStructureGrids _grids;
    private readonly TextBlock _position;
    private readonly Button _previous;
    private readonly Button _next;

    private IReadOnlyList<SqlRowSampleItem> _items = Array.Empty<SqlRowSampleItem>();
    private IReadOnlyList<Field> _fields = Array.Empty<Field>();
    private int _index;

    public SqlRowRecordView(SqlStructureGrids grids)
    {
        _grids = grids;
        Grid = grids.Create(
            (SqlKindText.Column, nameof(Field.Name)),
            new SqlStructureGrids.GridColumn(
                CommonText.Description, nameof(Field.Description), SqlStructureGrids.GridColumn.TextWidth, optional: true),
            new SqlStructureGrids.GridColumn(RowPreviewText.HeaderValue, nameof(Field.Text), fill: true)
            {
                AlwaysWrap = true,
                DimPath = nameof(Field.IsNull)
            });
        AutomationProperties.SetName(Grid, RowPreviewText.MenuOpenRecord);

        var back = SqlAssistChrome.CreateLinkButton(RowPreviewText.RecordBack);
        back.VerticalAlignment = VerticalAlignment.Center;
        back.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);

        _position = SqlAssistChrome.CreateHint("", SqlAssistChrome.DefaultMetrics);
        _position.VerticalAlignment = VerticalAlignment.Center;
        _position.Margin = new Thickness(12, 0, 6, 0);
        _previous = SqlAssistChrome.CreateIconButton(SqlIcon.PreviousMatch, RowPreviewText.PreviousRecord);
        _previous.Click += (_, _) => Move(-1);
        _next = SqlAssistChrome.CreateIconButton(SqlIcon.NextMatch, RowPreviewText.NextRecord);
        _next.Click += (_, _) => Move(1);

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 2) };
        toolbar.Children.Add(back);
        toolbar.Children.Add(_position);
        toolbar.Children.Add(_previous);
        toolbar.Children.Add(_next);
        SetDock(toolbar, Dock.Top);
        Children.Add(toolbar);
        Children.Add(Grid);
    }

    public event EventHandler? CloseRequested;

    /// <summary>換到另一筆，同一批欄位的值全部換過。</summary>
    public event EventHandler? RecordChanged;

    public DataGrid Grid { get; }

    /// <summary>眼前這一筆；還沒打開過時 null。</summary>
    public SqlRowSampleItem? Current => _index < _items.Count ? _items[_index] : null;

    /// <param name="items">清單上看得到的那幾筆，照看到的次序；上一筆與下一筆跟著它走。</param>
    public void Show(IReadOnlyList<SqlRowSampleColumn> columns, IReadOnlyList<SqlRowSampleItem> items, int index)
    {
        _items = items;
        _index = index;
        _fields = columns.Select((column, order) => new Field(column, order, items[index])).ToArray();
        Grid.ItemsSource = _fields;
        _grids.CollapseEmptyColumns(Grid, _fields);
        ShowPosition();
        RecordChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Move(int step)
    {
        var index = _index + step;
        if (index < 0 || index >= _items.Count) return;

        _index = index;
        foreach (var field in _fields) field.Item = _items[index];
        ShowPosition();
        RecordChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowPosition()
    {
        _position.Text = RowPreviewText.RecordPosition(_index + 1, _items.Count);
        _previous.IsEnabled = _index > 0;
        _next.IsEnabled = _index < _items.Count - 1;
    }
}
