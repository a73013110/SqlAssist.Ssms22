using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;
using SqlAssist.Core.Localization;
using SqlAssist.Core.Snippets;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Snippets;

internal sealed class Choice<T>
{
    public Choice(T value, string label)
    {
        Value = value;
        Label = label;
    }

    public T Value { get; }

    public string Label { get; }
}

/// <summary>
/// Snippet 管理員。
/// </summary>
/// <remarks>
/// 不放進 Unified Settings：那裡只收 boolean、integer、enum 與 string，
/// 一份可增刪的清單塞不進去，所以獨立成一個對話框，由「工具 → SqlAssist」進入。
///
/// 介面以程式碼建構而不是 XAML，與擴充內其他 WPF 介面（浮動預覽）一致：
/// VSIX 專案裡多一組 XAML 就多一組 BAML 資源與建置設定，對這種規模的視窗
/// 划不來。
/// </remarks>
internal sealed class SqlSnippetManagerWindow : DialogWindow
{
    private readonly ObservableCollection<SqlSnippetDraft> _drafts = new();

    /// <summary>打開時的樣子；關窗前拿來分辨有沒有還沒儲存的變更。</summary>
    private readonly IReadOnlyList<SqlSnippetConfigurationEntry> _initial;

    /// <summary>套了搜尋字的清單。<see cref="_drafts"/> 永遠是整份：存檔與撞名檢查不受搜尋影響。</summary>
    private readonly ListCollectionView _visible;

    private readonly TextBox _searchBox;
    private readonly TextBlock _noMatchHint;
    private readonly ListBox _list;
    private readonly TextBox _shortcutBox;
    private readonly TextBox _titleBox;
    private readonly TextBox _descriptionBox;
    private readonly TextBox _codeBox;
    private readonly ComboBox _categoryBox;
    private readonly ComboBox _expansionModeBox;
    private readonly CheckBox _destructiveBox;
    private readonly CheckBox _followUpBox;
    private readonly DataGrid _placeholderGrid;
    private readonly TextBlock _statusText;
    private readonly StackPanel _editor;
    private readonly Button _removeButton;
    private readonly Button _restoreSelectedButton;
    private readonly Button _saveButton;
    private readonly bool _isReadOnly;

    /// <summary>
    /// 字級與行高。
    /// </summary>
    /// <remarks>
    /// 與浮動預覽同一套推導，只是基準值固定：預覽的基準值是設定項，
    /// 因為它貼在程式碼旁邊要跟編輯器的字級一起讀，對話框沒有這個問題。
    /// </remarks>
    private static readonly SqlAssistChrome.Metrics Metrics = SqlAssistChrome.DefaultMetrics;

    public SqlSnippetManagerWindow()
    {
        SqlAssistDialogs.Configure(this, SnippetWindowText.WindowTitle, 940, 700, minWidth: 760, minHeight: 520);

        var configuration = SqlSnippetStore.Configuration;
        _isReadOnly = SqlSnippetStore.IsReadOnly;

        foreach (var entry in configuration.Entries)
        {
            _drafts.Add(new SqlSnippetDraft(entry));
        }

        // 編輯中的一筆不即時重新篩選：標題改到一半就從清單上消失的話，表單會跟著被清掉。
        _visible = new ListCollectionView(_drafts);
        _initial = Snapshot();

        _searchBox = SqlAssistChrome.CreateTextBox(Metrics);
        _noMatchHint = SqlAssistChrome.CreateOverlayHint(SnippetWindowText.NoMatchingSnippets);
        _noMatchHint.Visibility = Visibility.Collapsed;
        _searchBox.TextChanged += (_, _) => ApplySearch();
        SqlAssistSurface.FocusOnFind(this, "片段管理員搜尋快捷鍵", () => _searchBox);

        _list = new ListBox
        {
            ItemsSource = _visible,
            DisplayMemberPath = nameof(SqlSnippetDraft.Caption),

            // 底色與外框由外面那一層 Surface 負責，清單自己不再畫一次。
            Background = Brushes.Transparent,
            BorderThickness = default,
            Padding = new Thickness(4),
            ItemContainerStyle = SqlAssistChrome.CreateListItemStyle(Metrics)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_list, SnippetWindowText.SnippetListAutomationName);
        _list.SelectionChanged += OnSelectionChanged;

        _shortcutBox = SqlAssistChrome.CreateTextBox(Metrics);
        _titleBox = SqlAssistChrome.CreateTextBox(Metrics);
        _descriptionBox = SqlAssistChrome.CreateTextBox(Metrics);

        _categoryBox = CreateChoiceBox(
            new[]
            {
                new Choice<SqlSnippetCategory>(SqlSnippetCategory.Select, "SELECT"),
                new Choice<SqlSnippetCategory>(SqlSnippetCategory.Dml, "DML"),
                new Choice<SqlSnippetCategory>(SqlSnippetCategory.Ddl, "DDL"),
                new Choice<SqlSnippetCategory>(SqlSnippetCategory.ControlFlow, SnippetWindowText.CategoryControlFlowChoice),
                new Choice<SqlSnippetCategory>(SqlSnippetCategory.Clause, SnippetWindowText.CategoryClauseChoice),
                new Choice<SqlSnippetCategory>(SqlSnippetCategory.Other, CommonText.Other)
            });
        _expansionModeBox = CreateChoiceBox(
            new[]
            {
                new Choice<SqlSnippetExpansionMode>(SqlSnippetExpansionMode.TabStops, SnippetWindowText.ExpansionModeTabStops),
                new Choice<SqlSnippetExpansionMode>(SqlSnippetExpansionMode.Caret, SnippetWindowText.ExpansionModeCaret)
            });

        _codeBox = SqlAssistChrome.CreateTextBox(Metrics);
        _codeBox.AcceptsReturn = true;
        _codeBox.AcceptsTab = true;
        _codeBox.TextWrapping = TextWrapping.NoWrap;
        _codeBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _codeBox.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _codeBox.FontFamily = SqlAssistChrome.CodeFont;
        // 長片段在自己的編輯區捲動，不把整份表單撐成數千像素。
        _codeBox.MinHeight = 180;
        _codeBox.MaxHeight = 280;

        _followUpBox = SqlAssistChrome.CreateCheckBox(SnippetWindowText.FollowUpCheckboxLabel);
        _followUpBox.Margin = new Thickness(0, 16, 0, 0);
        _expansionModeBox.SelectionChanged += (_, _) => UpdateFollowUpAvailability();

        _destructiveBox = SqlAssistChrome.CreateCheckBox(SnippetWindowText.DestructiveCheckboxLabel);
        _destructiveBox.Margin = new Thickness(0, 8, 0, 0);

        _placeholderGrid = CreatePlaceholderGrid();

        _statusText = SqlAssistChrome.CreateStatusText(Metrics);

        _editor = BuildEditor();
        _removeButton = CreateButton(CommonText.Delete, OnRemove);
        _restoreSelectedButton = CreateButton(SnippetWindowText.RestoreSelectedButton, OnRestoreSelected);
        _saveButton = CreateButton(CommonText.Save, OnSave, primary: true);
        Content = BuildLayout();

        if (_drafts.Count > 0)
        {
            _list.SelectedIndex = 0;
        }
        else
        {
            UpdateEditorEnabled();
        }

        ReportLoadState();

        if (_isReadOnly)
        {
            _saveButton.IsEnabled = false;
        }

        Closing += OnClosing;
    }

    private SqlSnippetDraft? Selected => _list.SelectedItem as SqlSnippetDraft;

    /// <summary>
    /// 佔位符表。
    /// </summary>
    /// <remarks>
    /// 樣式與浮動預覽的欄位表同一套：不畫格線、交替底色分列、
    /// 欄位標題只有下緣一條細線。一百多列的欄位表需要安靜，
    /// 三、四列的佔位符表更沒有理由吵。
    /// </remarks>
    private static DataGrid CreatePlaceholderGrid()
    {
        var grid = SqlAssistChrome.CreateDataGrid(Metrics, transparent: true);
        grid.MinHeight = 110;
        grid.MaxHeight = 200;

        // 名稱唯讀：它是從程式碼裡的 $名稱$ 推導出來的，在這裡改只會與程式碼分岔。
        grid.Columns.Add(SqlAssistChrome.CreateTextColumn(
            SnippetWindowText.PlaceholderLabel, nameof(SqlSnippetPlaceholderDraft.Id), new DataGridLength(140)));
        grid.Columns.Add(SqlAssistChrome.CreateTextColumn(
            SnippetWindowText.DefaultValueColumnHeader, nameof(SqlSnippetPlaceholderDraft.DefaultValue), new DataGridLength(200), editable: true));
        grid.Columns.Add(SqlAssistChrome.CreateTextColumn(
            CommonText.Description, nameof(SqlSnippetPlaceholderDraft.ToolTip), new DataGridLength(1, DataGridLengthUnitType.Star), editable: true));

        return grid;
    }

    private StackPanel BuildEditor()
    {
        var panel = new StackPanel();

        panel.Children.Add(CreateFieldPair(
            SnippetWindowText.ShortcutFieldLabel, _shortcutBox, SnippetWindowText.TitleFieldLabel, _titleBox));
        panel.Children.Add(SqlAssistChrome.CreateHint(
            SnippetWindowText.ShortcutHint, Metrics));

        panel.Children.Add(SqlAssistChrome.CreateLabel(CommonText.Description, Metrics));
        panel.Children.Add(_descriptionBox);

        var choices = CreateFieldPair(
            SnippetWindowText.CategoryFieldLabel, _categoryBox, SnippetWindowText.ExpansionModeFieldLabel, _expansionModeBox);
        choices.Margin = new Thickness(0, 16, 0, 0);
        panel.Children.Add(choices);

        panel.Children.Add(SqlAssistChrome.CreateLabel(SnippetWindowText.CodeFieldLabel, Metrics));
        panel.Children.Add(_codeBox);
        panel.Children.Add(SqlAssistChrome.CreateHint(SnippetWindowText.CodeHint, Metrics));

        panel.Children.Add(_destructiveBox);

        panel.Children.Add(_followUpBox);
        panel.Children.Add(SqlAssistChrome.CreateHint(
            SnippetWindowText.FollowUpHint,
            Metrics));

        panel.Children.Add(SqlAssistChrome.CreateLabel(SnippetWindowText.PlaceholderLabel, Metrics));

        var placeholders = SqlAssistChrome.CreateSurface(_placeholderGrid);
        placeholders.Padding = new Thickness(0, 0, 0, 4);
        panel.Children.Add(placeholders);

        return panel;
    }

    private static Grid CreateFieldPair(string firstTitle, Control first, string secondTitle, Control second)
    {
        var pair = new Grid();
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        void AddField(string title, Control control, int column)
        {
            var field = SqlAssistChrome.CreateField(title, control, control);
            Grid.SetColumn(field, column);
            pair.Children.Add(field);
        }

        AddField(firstTitle, first, 0);
        AddField(secondTitle, second, 2);
        return pair;
    }

    private Grid BuildLayout()
    {
        var root = new Grid { Margin = SqlAssistChrome.DialogPadding };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var left = new DockPanel();
        var listButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 8, 0, 0)
        };
        foreach (var button in new[]
        {
            CreateButton(SnippetWindowText.AddButton, OnAdd),
            CreateButton(SnippetWindowText.DuplicateButton, OnDuplicate),
            _removeButton
        })
        {
            button.MinWidth = SqlAssistChrome.DialogButtonMinWidth;
            button.Margin = new Thickness(listButtons.Children.Count == 0 ? 0 : 8, 0, 0, 0);
            listButtons.Children.Add(button);
        }
        DockPanel.SetDock(listButtons, Dock.Bottom);
        left.Children.Add(listButtons);

        var search = SqlAssistChrome.CreateSearchBar(
            _searchBox, SnippetWindowText.SearchBoxAutomationName, SnippetWindowText.SearchBoxToolTip);
        search.Margin = new Thickness(0, 0, 0, SqlAssistChrome.Spacing.Group);
        DockPanel.SetDock(search, Dock.Top);
        left.Children.Add(search);

        var list = new Grid();
        list.Children.Add(_list);
        list.Children.Add(_noMatchHint);
        left.Children.Add(SqlAssistChrome.CreateSurface(list));

        Grid.SetRow(left, 0);
        Grid.SetColumn(left, 0);
        root.Children.Add(left);

        var scroll = new ScrollViewer
        {
            Content = _editor,
            Margin = new Thickness(18, 0, 0, 0),

            // 捲軸出現時不要壓到欄位的右緣，先把它的寬度留出來。
            Padding = new Thickness(0, 0, 8, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 0);
        Grid.SetColumn(scroll, 1);
        root.Children.Add(scroll);

        var utilities = new[]
        {
            CreateButton(SnippetWindowText.RevealFileButton, OnRevealFile),
            _restoreSelectedButton,
            CreateButton(SnippetWindowText.RestoreDefaultsButton, OnRestoreDefaults)
        };

        // 整個視窗只有這一顆按鈕帶底色；主要動作只能有一個，多給一個就沒有主要。
        _saveButton.IsDefault = true;
        var cancel = CreateButton(CommonText.Cancel, (_, _) => Close());
        cancel.IsCancel = true;
        var footer = SqlAssistChrome.CreateDialogFooter(utilities, _statusText, cancel, _saveButton);

        Grid.SetRow(footer, 1);
        Grid.SetColumnSpan(footer, 2);
        root.Children.Add(footer);

        return root;
    }

    private static Button CreateButton(string text, RoutedEventHandler handler, bool primary = false)
    {
        // 寬度與間距由擺放的那一列決定：頁尾交給 CreateDialogFooter，清單按鈕列自己排。
        var button = SqlAssistChrome.CreateButton(text, Metrics, primary);
        button.Click += handler;
        return button;
    }

    private static ComboBox CreateChoiceBox<T>(IEnumerable<Choice<T>> choices)
    {
        var box = SqlAssistChrome.CreateComboBox(Metrics);
        box.ItemsSource = choices;
        box.DisplayMemberPath = nameof(Choice<T>.Label);
        box.SelectedValuePath = nameof(Choice<T>.Value);
        return box;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs eventArgs)
    {
        // 換選取之前先把畫面上的值收回上一筆，否則編輯到一半切走就沒了。
        foreach (var removed in eventArgs.RemovedItems.OfType<SqlSnippetDraft>())
        {
            PullFromEditor(removed);
        }

        PushToEditor(Selected);
        UpdateEditorEnabled();

        // 清單上只標得下「不符規則」四個字，原因要選起來才看得到。不改成一直清空
        // 狀態列：讀檔問題與唯讀原因也顯示在同一行，選個項目就把它抹掉的話，
        // 使用者再也找不回那句話。
        if (Selected?.ValidationError is { } violation)
        {
            _statusText.Text = SnippetWindowText.InvalidBlocksSave(violation);
        }
    }

    private void PushToEditor(SqlSnippetDraft? draft)
    {
        _shortcutBox.Text = draft?.Shortcut ?? string.Empty;
        _titleBox.Text = draft?.Title ?? string.Empty;
        _descriptionBox.Text = draft?.Description ?? string.Empty;
        _codeBox.Text = draft?.Code ?? string.Empty;
        _categoryBox.SelectedValue = draft?.Category ?? SqlSnippetCategory.Other;
        _expansionModeBox.SelectedValue = draft?.ExpansionMode ?? SqlSnippetExpansionMode.Caret;
        _destructiveBox.IsChecked = draft?.IsDestructive ?? false;
        _followUpBox.IsChecked = draft?.TriggerFollowUp ?? false;
        _placeholderGrid.ItemsSource = draft?.Placeholders;
        UpdateFollowUpAvailability();
    }

    private void PullFromEditor(SqlSnippetDraft? draft)
    {
        if (draft is null || draft.IsDisabled)
        {
            return;
        }

        // 格子還在編輯狀態時，繫結的值尚未寫回來源物件。
        _placeholderGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);

        draft.Shortcut = _shortcutBox.Text;
        draft.Title = _titleBox.Text;
        draft.Description = _descriptionBox.Text;
        draft.Code = _codeBox.Text;
        draft.Category = _categoryBox.SelectedValue is SqlSnippetCategory category
            ? category
            : SqlSnippetCategory.Other;
        draft.ExpansionMode = _expansionModeBox.SelectedValue is SqlSnippetExpansionMode mode
            ? mode
            : SqlSnippetExpansionMode.Caret;
        draft.IsDestructive = _destructiveBox.IsChecked == true;
        draft.TriggerFollowUp = _followUpBox.IsChecked == true;

        draft.RefreshCustomization();
    }

    /// <summary>
    /// 沒有選取任何一筆時把右半邊整個關掉。
    /// </summary>
    /// <remarks>
    /// 同時壓低透明度：關掉的控制項自己會變淡，但標題與說明是純文字，
    /// 不會有任何反應——只關掉不壓淡的結果是「一半的字看起來還是可以編輯」。
    /// </remarks>
    private void UpdateEditorEnabled()
    {
        var enabled = !_isReadOnly && Selected is { IsDisabled: false };
        _editor.IsEnabled = enabled;
        _editor.Opacity = enabled ? 1.0 : 0.4;
        _restoreSelectedButton.IsEnabled = !_isReadOnly && Selected is
        {
            IsBuiltIn: true,
            IsCustomized: true
        };

        // 內建片段刪不掉，只能停用；按鈕說的是按下去真正會發生的事。
        _removeButton.Content = Selected switch
        {
            { IsBuiltIn: true, IsDisabled: true } => SnippetWindowText.EnableActionLabel,
            { IsBuiltIn: true } => SnippetWindowText.DisableActionLabel,
            _ => CommonText.Delete
        };
        _removeButton.IsEnabled = Selected is not null;
    }

    private void OnAdd(object sender, RoutedEventArgs eventArgs)
    {
        if (RejectReadOnly())
        {
            return;
        }

        PullFromEditor(Selected);

        var draft = new SqlSnippetDraft
        {
            Shortcut = NextShortcut(),
            Title = SnippetWindowText.NewSnippetTitle,
            Code = string.Empty
        };

        AddAndEdit(draft);
    }

    private void OnDuplicate(object sender, RoutedEventArgs eventArgs)
    {
        if (RejectReadOnly())
        {
            return;
        }

        PullFromEditor(Selected);

        if (Selected is not { } source)
        {
            return;
        }

        var copy = new SqlSnippetDraft(source.ToSnippet())
        {
            Shortcut = NextShortcut(source.Shortcut)
        };
        copy.MakeCustomCopy();

        AddAndEdit(copy);
    }

    private void AddAndEdit(SqlSnippetDraft draft)
    {
        _drafts.Add(draft);
        Reveal(draft);
        _shortcutBox.SelectAll();
    }

    /// <summary>選到這一筆並把焦點放到捷徑；被搜尋擋住時先清掉搜尋字，否則選不到。</summary>
    private void Reveal(SqlSnippetDraft draft)
    {
        if (!_visible.Contains(draft))
        {
            _searchBox.Clear();
        }

        _list.SelectedItem = draft;
        _list.ScrollIntoView(draft);
        _shortcutBox.Focus();
    }

    private void ApplySearch()
    {
        // 先收回表單：這一筆可能就是要被篩掉的那一筆，而比對要看的是編輯中的內容。
        PullFromEditor(Selected);

        var search = new SqlSnippetSearch(_searchBox.Text);
        _visible.Filter = search.IsEmpty ? null : item => ((SqlSnippetDraft)item).Matches(search);
        _noMatchHint.Visibility = SqlAssistChrome.VisibleWhen(_visible.IsEmpty && !search.IsEmpty);

        if (_list.SelectedItem is null && !_visible.IsEmpty)
        {
            _list.SelectedIndex = 0;
        }
    }

    /// <summary>自訂片段是刪除；內建片段在停用與啟用之間切換。</summary>
    private void OnRemove(object sender, RoutedEventArgs eventArgs)
    {
        if (RejectReadOnly() || Selected is not { } draft)
        {
            return;
        }

        PullFromEditor(draft);

        if (!ConfirmRemove(draft))
        {
            return;
        }

        if (draft.IsBuiltIn)
        {
            draft.ToggleDisabled();
            UpdateEditorEnabled();
            return;
        }

        // 位置要從看得見的清單上算：搜尋時整份裡的下一筆可能根本沒列出來。
        var index = _list.SelectedIndex;
        _drafts.Remove(draft);
        _list.SelectedIndex = Math.Min(index, _list.Items.Count - 1);
        _noMatchHint.Visibility = SqlAssistChrome.VisibleWhen(_visible.IsEmpty && _drafts.Count > 0);
    }

    /// <summary>啟用是把東西加回來，不必問。</summary>
    private bool ConfirmRemove(SqlSnippetDraft draft) => draft switch
    {
        { IsBuiltIn: true, IsDisabled: true } => true,
        { IsBuiltIn: true } => SqlAssistConfirmationWindow.Confirm(
            this,
            SnippetWindowText.ConfirmDisableTitle,
            SnippetWindowText.ConfirmDisableMessage(draft.Caption),
            SnippetWindowText.ConfirmDisableDetail,
            SnippetWindowText.DisableActionLabel),
        _ => SqlAssistConfirmationWindow.Confirm(
            this,
            SnippetWindowText.ConfirmDeleteTitle,
            SnippetWindowText.ConfirmDeleteMessage(draft.Caption),
            SnippetWindowText.ConfirmDeleteDetail,
            CommonText.Delete)
    };

    private void OnRestoreDefaults(object sender, RoutedEventArgs eventArgs)
    {
        if (RejectReadOnly())
        {
            return;
        }

        var confirmed = SqlAssistConfirmationWindow.Confirm(
            this,
            SnippetWindowText.ConfirmRestoreDefaultsTitle,
            SnippetWindowText.ConfirmRestoreDefaultsMessage(SqlSnippetDefaults.Current.Snippets.Count),
            SnippetWindowText.ConfirmRestoreDefaultsDetail,
            SnippetWindowText.RestoreDefaultsButton);

        if (!confirmed)
        {
            return;
        }

        _drafts.Clear();

        foreach (var snippet in SqlSnippetDefaults.Current.Snippets)
        {
            _drafts.Add(new SqlSnippetDraft(new SqlSnippetConfigurationEntry(
                snippet,
                isBuiltIn: true,
                isCustomized: false,
                isDisabled: false)));
        }

        // 還原的是整份，搜尋字留著只會讓人以為少了幾筆。
        _searchBox.Clear();
        _list.SelectedIndex = 0;
        UpdateEditorEnabled();
    }

    private void OnRestoreSelected(object sender, RoutedEventArgs eventArgs)
    {
        if (RejectReadOnly())
        {
            return;
        }

        PullFromEditor(Selected);

        if (Selected is not { IsBuiltIn: true } draft ||
            !SqlSnippetDefaults.Current.TryGetById(draft.Id, out var definition))
        {
            return;
        }

        draft.Restore(definition);
        PushToEditor(draft);
        UpdateEditorEnabled();
    }

    private void OnRevealFile(object sender, RoutedEventArgs eventArgs)
    {
        try
        {
            var path = SqlSnippetStore.FilePath;

            // 檔案還沒建立時退而求其次開資料夾，總比彈一個「找不到」好。
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                {
                    UseShellExecute = true
                });
                return;
            }

            var directory = Path.GetDirectoryName(path);

            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
                Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
            }
        }
        catch (Exception exception)
        {
            // 不走 SqlAssistPlatformGuard：使用者按了按鈕卻什麼都沒開，
            // 沒有訊息的話只會被當成按鈕壞了。
            SqlAssistDiagnostics.WriteAlways($"開啟 Snippet 檔案位置失敗：{exception}");
            _statusText.Text = SnippetWindowText.RevealFileFailedStatus(exception.Message);
        }
    }

    private void OnSave(object sender, RoutedEventArgs eventArgs)
    {
        if (RejectReadOnly())
        {
            return;
        }

        PullFromEditor(Selected);

        // 停用與被遮住的也要交出去：停用是使用者的決定，不寫下來下一次載入又會回來；
        // 被遮住是計算結果，漏掉它等於在檔案裡把它刪掉。
        var entries = Snapshot();
        var invalid = SqlSnippetValidation.FindInvalid(entries, out var error);

        if (invalid >= 0)
        {
            Reveal(_drafts[invalid]);
            _statusText.Text = SnippetWindowText.CaptionError(_drafts[invalid].Caption, error);
            return;
        }

        if (!SqlSnippetStore.Save(entries))
        {
            _statusText.Text = SnippetWindowText.SaveFailedStatus(SqlSnippetStore.LastError);
            return;
        }

        SqlAssistDiagnostics.WriteAlways(
            $"Snippet 已更新，共 {SqlSnippetStore.Current.Count} 筆生效");
        // 已經寫進檔案了，關窗時不再問要不要捨棄。
        Closing -= OnClosing;
        DialogResult = true;
        Close();
    }

    private SqlSnippetConfigurationEntry[] Snapshot() => _drafts.Select(draft => draft.ToEntry()).ToArray();

    /// <summary>取消、Esc 與標題列的 X 都走到這裡：有還沒儲存的變更就先問。</summary>
    private void OnClosing(object? sender, CancelEventArgs eventArgs)
    {
        PullFromEditor(Selected);

        if (_isReadOnly || SqlSnippetMerger.AreEquivalent(_initial, Snapshot()))
        {
            return;
        }

        SqlUserAction.Run(
            "確認捨棄片段變更",
            () => eventArgs.Cancel = !SqlAssistConfirmationWindow.Confirm(
                this,
                SnippetWindowText.DiscardTitle,
                SnippetWindowText.DiscardMessage,
                SnippetWindowText.DiscardDetail,
                SnippetWindowText.DiscardTitle),
            message =>
            {
                // 問不出來就先不關：關掉等於替使用者選了捨棄。
                eventArgs.Cancel = true;
                _statusText.Text = message;
            });
    }

    private string NextShortcut(string? baseName = null) => SqlSnippetValidation.NextShortcut(
        string.IsNullOrWhiteSpace(baseName) ? "new" : baseName!.Trim(),
        _drafts.Select(item => item.Shortcut ?? string.Empty));

    private void ReportLoadState()
    {
        if (SqlSnippetStore.LastError is { } error)
        {
            // 檔案讀壞時畫面仍列內建值，但使用者資料沒有套上；必須講清楚並保持唯讀，
            // 否則看起來像「自訂項目被刪光」，再存一次就真的覆蓋原檔。
            _statusText.Text = SnippetWindowText.LoadErrorStatus(error);
            return;
        }

        // 手改檔案帶進來的單筆違規比整份壞掉輕，不切唯讀也不丟掉資料——但要在
        // 一開啟就講出有幾筆，否則使用者只會在清單裡看到一個標記，不知道去哪裡找。
        var invalid = _drafts.Count(item => item.ValidationError is not null);

        if (invalid > 0)
        {
            _statusText.Text = SnippetWindowText.InvalidCountStatus(invalid);
        }
    }

    private void UpdateFollowUpAvailability()
    {
        var enabled = _expansionModeBox.SelectedValue is SqlSnippetExpansionMode.Caret;
        _followUpBox.IsEnabled = enabled;

        if (!enabled)
        {
            _followUpBox.IsChecked = false;
        }
    }

    private bool RejectReadOnly()
    {
        if (!_isReadOnly)
        {
            return false;
        }

        _statusText.Text = SqlSnippetStore.LastError ?? SnippetWindowText.ReadOnlyStatus;
        return true;
    }
}
