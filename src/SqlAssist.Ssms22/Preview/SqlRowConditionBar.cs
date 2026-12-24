using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using SqlAssist.Core.Sampling;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 「資料」分頁的條件列：打 <c>WHERE</c> 後面那一段，下面一行輪流放建議、錯誤與宿主的摘要。
/// </summary>
/// <remarks>
/// 三樣東西共用同一行：打字時要的是欄名，送出後要的是哪裡寫錯，沒事時才看摘要，不會同時需要。
/// 建議不開浮動清單：浮動預覽本身已經是一個 Popup，再疊一層會牽動它的焦點判斷，而能選的只有
/// 眼前這張表的欄位，一行放得下最像的幾個。
///
/// 可以打好幾行，不是因為條件會很長：單行的輸入框貼上兩行只留第一行，剩下半句的條件照樣能跑，
/// 結果卻不是他要的那一份。
/// </remarks>
internal sealed class SqlRowConditionBar : UserControl
{
    /// <summary>超過就自己捲；再高會把下面的資料擠到看不見。</summary>
    private const int MaximumLines = 4;

    private const int MaximumSuggestions = 8;

    private readonly SqlTextEditor _editor = new("", MaximumLines);
    private readonly TextBlock _hint;
    private readonly Button _clear;
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer _strip;
    private readonly DockPanel _suggestions = new();
    private readonly DockPanel _error = new();
    private readonly TextBlock _errorText;
    private readonly ContentPresenter _detail = new();

    private IReadOnlyList<SqlConditionColumn> _columns = Array.Empty<SqlConditionColumn>();
    private SqlRowConditionCompletion _completion = SqlRowConditionCompletion.None;
    private int _selected;

    /// <summary>整段換掉文字的期間：不是使用者在打字，不跳建議也不通知。</summary>
    private bool _replacing;

    public SqlRowConditionBar()
    {
        AutomationProperties.SetName(_editor.Input, RowPreviewText.ConditionName);
        _editor.Input.ToolTip = RowPreviewText.ConditionToolTip;
        _editor.Input.PreviewKeyDown += OnKeyDown;
        _editor.Input.SelectionChanged += (_, _) =>
        {
            // 游標走開之後那幾個建議換掉的是別的地方；沒開著時不因為路過就跳出來。
            if (IsSuggesting && !_replacing) UpdateSuggestions();
        };
        _editor.Changed += (_, _) => OnTextChanged();

        _hint = SqlAssistChrome.CreateHint(RowPreviewText.ConditionHint, SqlAssistChrome.DefaultMetrics);
        _hint.Margin = new Thickness(8, 0, 4, 0);
        _hint.VerticalAlignment = VerticalAlignment.Center;
        _hint.TextWrapping = TextWrapping.NoWrap;
        _hint.TextTrimming = TextTrimming.CharacterEllipsis;
        _hint.IsHitTestVisible = false;

        var field = new Grid();
        field.Children.Add(_editor);
        field.Children.Add(_hint);

        var apply = SqlAssistChrome.CreateIconButton(SqlIcon.Execute, RowPreviewText.ApplyCondition);
        apply.Focusable = false;
        apply.Click += (_, _) => Submit();

        _clear = SqlAssistChrome.CreateIconButton(SqlIcon.Clear, RowPreviewText.ClearCondition);
        _clear.Focusable = false;
        _clear.IsEnabled = false;
        _clear.Click += (_, _) =>
        {
            Replace("", 0);
            _editor.Input.Focus();
            Cleared?.Invoke(this, EventArgs.Empty);
        };

        var bar = SqlAssistChrome.CreateInputBar(SqlIcon.Filter, field, _clear, apply);
        bar.SetResourceReference(Border.BackgroundProperty, ScriptResource.Background);

        // 著色資源掛在這一層：樣板只留內容，主題替宿主設的底色才不會露在圓角外面。
        ScriptHost = new ContentControl
        {
            Focusable = false,
            Content = bar,
            Template = new ControlTemplate(typeof(ContentControl)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }
        };

        _strip = SqlAssistChrome.CreateHorizontalStrip(_chips, RowPreviewText.SuggestedColumns);
        _strip.Focusable = false;
        var keys = SqlAssistChrome.CreateHint(RowPreviewText.SuggestionKeys, SqlAssistChrome.DefaultMetrics);
        keys.VerticalAlignment = VerticalAlignment.Center;
        keys.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(keys, Dock.Right);
        _suggestions.Children.Add(keys);
        _suggestions.Children.Add(_strip);

        var warning = SqlAssistChrome.CreateIcon(SqlIcon.Warning);
        warning.Margin = new Thickness(0, 0, 6, 0);
        warning.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(warning, Dock.Left);
        _errorText = SqlAssistChrome.CreateHint("", SqlAssistChrome.DefaultMetrics);
        _errorText.VerticalAlignment = VerticalAlignment.Center;
        _errorText.Margin = default;
        _errorText.WithTheme(TextBlock.ForegroundProperty, ThemeBrush.WarningForeground);
        _error.Children.Add(warning);
        _error.Children.Add(_errorText);

        var line = new Grid { MinHeight = 28, Margin = new Thickness(2, 2, 2, 0) };
        line.Children.Add(_suggestions);
        line.Children.Add(_error);
        line.Children.Add(_detail);

        var layout = new StackPanel();
        layout.Children.Add(ScriptHost);
        layout.Children.Add(line);
        Content = layout;
        Focusable = false;
        ShowLine();
    }

    /// <summary>按下 Enter、F5 或套用。</summary>
    public event EventHandler? Submitted;

    /// <summary>按下清除；文字已經是空的。</summary>
    public event EventHandler? Cleared;

    /// <summary>使用者改了文字。</summary>
    public event EventHandler? Edited;

    /// <summary>著色資源掛在這裡；由握有 SSMS 服務的那一層掛上，這裡不碰。</summary>
    public Control ScriptHost { get; }

    public TextBox Input => _editor.Input;

    public string Text => _editor.Text;

    /// <summary>沒有建議也沒有錯誤時，那一行放什麼。</summary>
    public UIElement Detail
    {
        set => _detail.Content = value;
    }

    /// <summary>可以帶入的欄位；換一張表就換一份。</summary>
    public IReadOnlyList<SqlConditionColumn> Columns
    {
        set
        {
            _columns = value;
            CloseSuggestions();
        }
    }

    public bool IsSuggesting => _completion.Columns.Count > 0;

    public void RefreshColors() => _editor.RefreshColors();

    /// <summary>換一張表：放上那張表的條件，上一張的錯誤與建議一起收掉。</summary>
    public void Reset(string text)
    {
        ShowError("");
        CloseSuggestions();
        if (text == Text) return;

        _replacing = true;
        // 直接換掉而不是取代選取：上一張表的條件不該還能用 Ctrl+Z 叫回來。
        _editor.Input.Text = text;
        _replacing = false;
    }

    /// <summary>在現有的條件後面再加一個；使用者可以用 Ctrl+Z 收回。</summary>
    public void Append(string condition)
    {
        var text = SqlRowCondition.Append(Text, condition);
        Replace(text, text.Length);
    }

    /// <summary>空字串收掉錯誤；改了文字也會收掉。</summary>
    public void ShowError(string message)
    {
        _errorText.Text = message;
        ShowLine();
    }

    /// <summary>收起建議；本來就沒有時回 false，讓 Esc 往下做別的事。</summary>
    public bool CloseSuggestions()
    {
        if (!IsSuggesting) return false;
        Suggest(SqlRowConditionCompletion.None);
        return true;
    }

    private void Submit()
    {
        CloseSuggestions();
        Submitted?.Invoke(this, EventArgs.Empty);
    }

    private void OnTextChanged()
    {
        _hint.Visibility = SqlAssistChrome.VisibleWhen(Text.Length == 0);
        _clear.IsEnabled = Text.Length > 0;
        if (_replacing) return;

        _errorText.Text = "";
        UpdateSuggestions();
        Edited?.Invoke(this, EventArgs.Empty);
    }

    private void Replace(string text, int caret)
    {
        _replacing = true;
        _editor.Input.SelectAll();
        _editor.Input.SelectedText = text;
        _editor.Input.CaretIndex = caret;
        _replacing = false;

        ShowError("");
        CloseSuggestions();
        Edited?.Invoke(this, EventArgs.Empty);
    }

    private void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (args.KeyboardDevice.Modifiers != ModifierKeys.None) return;

        switch (args.Key)
        {
            // Enter 一律是送出，不管有沒有建議：打完整句的人不看建議，被換掉一個字才送出去的條件是錯的。
            case Key.Enter:
            case Key.F5:
                Submit();
                break;

            case Key.Tab when IsSuggesting:
                Accept(_completion.Columns[_selected]);
                break;

            case Key.Down when IsSuggesting:
                Select((_selected + 1) % _completion.Columns.Count);
                break;

            case Key.Up when IsSuggesting:
                Select((_selected + _completion.Columns.Count - 1) % _completion.Columns.Count);
                break;

            default:
                return;
        }

        args.Handled = true;
    }

    private void UpdateSuggestions() =>
        Suggest(SqlRowConditionCompletion.Find(Text, _editor.Input.CaretIndex, _columns, MaximumSuggestions));

    private void Suggest(SqlRowConditionCompletion completion)
    {
        _completion = completion;
        _chips.Children.Clear();

        foreach (var column in completion.Columns)
        {
            _chips.Children.Add(CreateChip(column));
        }

        if (IsSuggesting)
        {
            _strip.ScrollToLeftEnd();
            Select(0);
        }

        ShowLine();
    }

    private RadioButton CreateChip(SqlConditionColumn column)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(SqlAssistChrome.CreateButtonText(column.Name));

        if (!string.IsNullOrWhiteSpace(column.Description))
        {
            var description = SqlAssistChrome.CreateHint(column.Description!, SqlAssistChrome.DefaultMetrics);
            description.Margin = new Thickness(6, 0, 0, 0);
            description.MaxWidth = 140;
            description.TextWrapping = TextWrapping.NoWrap;
            description.TextTrimming = TextTrimming.CharacterEllipsis;
            label.Children.Add(description);
        }

        var chip = new RadioButton { Content = label, Style = SqlAssistChrome.CreatePillOptionStyle(), Focusable = false };
        AutomationProperties.SetName(chip, column.Name);
        chip.Click += (_, _) => Accept(column);
        return chip;
    }

    private void Select(int index)
    {
        _selected = index;
        var chip = (RadioButton)_chips.Children[index];
        chip.IsChecked = true;
        chip.BringIntoView();
    }

    private void Accept(SqlConditionColumn column)
    {
        var (text, caret) = _completion.Accept(Text, column);
        Replace(text, caret);
        _editor.Input.Focus();
    }

    private void ShowLine()
    {
        var hasError = _errorText.Text.Length > 0;
        _suggestions.Visibility = SqlAssistChrome.VisibleWhen(IsSuggesting);
        _error.Visibility = SqlAssistChrome.VisibleWhen(!IsSuggesting && hasError);
        _detail.Visibility = SqlAssistChrome.VisibleWhen(!IsSuggesting && !hasError);
    }
}
