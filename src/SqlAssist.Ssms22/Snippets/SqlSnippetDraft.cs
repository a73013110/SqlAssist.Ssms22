using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using SqlAssist.Core.Keywords;
using SqlAssist.Core.Localization;
using SqlAssist.Core.Snippets;

namespace SqlAssist.Ssms22.Snippets;

/// <summary>
/// 編輯中的一筆 Snippet。
/// </summary>
/// <remarks>
/// 與 <see cref="SqlSnippet"/> 分開：模型是不可變的，而編輯途中的內容本來就是
/// 半成品——捷徑可能暫時空白、程式碼可能只打了一半。把兩者混在一起會逼著
/// 模型接受無效狀態。
/// </remarks>
internal sealed class SqlSnippetDraft : INotifyPropertyChanged
{
    private string _id = SqlSnippetIdentity.NewCustomId();
    private string _shortcut = string.Empty;
    private string _title = string.Empty;
    private string _description = string.Empty;
    private string _code = string.Empty;
    private bool _triggerFollowUp;
    private SqlSnippetCategory _category = SqlSnippetCategory.Other;
    private bool _isDestructive;
    private SqlSnippetExpansionMode _expansionMode = SqlSnippetExpansionMode.TabStops;
    private SqlKeywordPosition _positions = SqlKeywordPosition.Any;
    private bool _isCustomized;
    private bool _isDisabled;
    private bool _isShadowed;

    public SqlSnippetDraft()
    {
    }

    public SqlSnippetDraft(SqlSnippet snippet)
    {
        _id = string.IsNullOrWhiteSpace(snippet.Id) ? SqlSnippetIdentity.NewCustomId() : snippet.Id;
        _shortcut = snippet.Shortcut;
        _title = snippet.Title;
        _description = snippet.Description;
        _code = snippet.Code;
        _triggerFollowUp = snippet.TriggerFollowUp;
        _category = snippet.Category;
        _isDestructive = snippet.IsDestructive;
        _expansionMode = snippet.ExpansionMode;
        _positions = snippet.Positions;

        foreach (var placeholder in snippet.Placeholders)
        {
            Placeholders.Add(new SqlSnippetPlaceholderDraft(placeholder));
        }
    }

    public SqlSnippetDraft(SqlSnippetConfigurationEntry entry) : this(entry.Snippet)
    {
        IsBuiltIn = entry.IsBuiltIn;
        _isCustomized = entry.IsCustomized;
        _isDisabled = entry.IsDisabled;
        _isShadowed = entry.IsShadowed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => _id;

    public bool IsBuiltIn { get; private set; }

    public bool IsCustomized
    {
        get => _isCustomized;
        private set
        {
            if (Set(ref _isCustomized, value))
            {
                Notify(nameof(Caption));
            }
        }
    }

    public bool IsDisabled
    {
        get => _isDisabled;
        private set
        {
            if (Set(ref _isDisabled, value))
            {
                Notify(nameof(Caption));
            }
        }
    }

    /// <summary>
    /// 捷徑被另一筆優先的項目佔走。
    /// </summary>
    /// <remarks>
    /// 只是這一輪的計算結果，不是使用者的決定，因此不能寫成停用紀錄——
    /// 改掉撞名的那一筆之後這一筆就會自己回來。改了捷徑就當場解除，
    /// 使用者才看得出「這樣改就對了」。
    /// </remarks>
    public bool IsShadowed
    {
        get => _isShadowed;
        private set
        {
            if (Set(ref _isShadowed, value))
            {
                Notify(nameof(Caption));
            }
        }
    }

    public string Shortcut
    {
        get => _shortcut;
        set
        {
            if (Set(ref _shortcut, value))
            {
                // 改了捷徑就不再撞名，遮住的狀態當場解除。
                IsShadowed = false;

                // 清單左欄顯示的是「捷徑 — 標題」，改捷徑要即時反映。
                Notify(nameof(Caption));
            }
        }
    }

    public string Title
    {
        get => _title;
        set
        {
            if (Set(ref _title, value))
            {
                Notify(nameof(Caption));
            }
        }
    }

    public string Description
    {
        get => _description;
        set => Set(ref _description, value);
    }

    public string Code
    {
        get => _code;
        set
        {
            if (Set(ref _code, value))
            {
                SyncPlaceholders();

                // 標題帶著「不符規則」的標記，而包夾錨點那一條看的是樣板。
                Notify(nameof(Caption));
            }
        }
    }

    public bool TriggerFollowUp
    {
        get => _triggerFollowUp;
        set => Set(ref _triggerFollowUp, value);
    }

    public SqlSnippetCategory Category
    {
        get => _category;
        set
        {
            if (Set(ref _category, value))
            {
                Notify(nameof(Caption));
            }
        }
    }

    public bool IsDestructive
    {
        get => _isDestructive;
        set => Set(ref _isDestructive, value);
    }

    public SqlSnippetExpansionMode ExpansionMode
    {
        get => _expansionMode;
        set => Set(ref _expansionMode, value);
    }

    public SqlKeywordPosition Positions
    {
        get => _positions;
        set => Set(ref _positions, value);
    }

    public ObservableCollection<SqlSnippetPlaceholderDraft> Placeholders { get; } = new();

    /// <summary>
    /// 這一筆不符規則的原因；<c>null</c> 代表沒問題。
    /// </summary>
    /// <remarks>
    /// 每次讀都重算而不是從載入時的結果抄一份：使用者改掉捷徑或樣板之後標記要
    /// 當場消失，才看得出「這樣改就對了」。判斷與存檔、載入同一份
    /// （<see cref="SqlSnippetValidation"/>），所以清單上沒有標記的那一筆不會
    /// 在按下儲存時突然被退回。
    /// </remarks>
    public string? ValidationError =>
        IsDisabled || SqlSnippetValidation.Validate(Shortcut?.Trim(), Code, IsShadowed, out var error)
            ? null
            : error;

    public string Caption
    {
        get
        {
            var title = string.IsNullOrWhiteSpace(Title) ||
                          string.Equals(Title, Shortcut, StringComparison.Ordinal)
                ? Shortcut
                : $"{Shortcut} — {Title}";
            var caption = $"[{CategoryLabel(Category)}] {title}";

            if (IsDisabled)
            {
                return caption + SnippetWindowText.DisabledSuffix;
            }

            // 排在「被佔用」前面：不符規則要使用者動手改，而且整份存不回去；
            // 被佔用改掉撞名的那一筆就自己解除。
            if (ValidationError is not null)
            {
                return caption + SnippetWindowText.InvalidSuffix;
            }

            if (IsShadowed)
            {
                return caption + SnippetWindowText.ShadowedSuffix;
            }

            return IsBuiltIn && IsCustomized ? caption + SnippetWindowText.CustomizedSuffix : caption;
        }
    }

    private static string CategoryLabel(SqlSnippetCategory category)
    {
        return category switch
        {
            SqlSnippetCategory.Select => "SELECT",
            SqlSnippetCategory.Dml => "DML",
            SqlSnippetCategory.Ddl => "DDL",
            SqlSnippetCategory.ControlFlow => SnippetWindowText.CategoryControlFlow,
            SqlSnippetCategory.Clause => SnippetWindowText.CategoryClause,
            _ => CommonText.Other
        };
    }

    /// <summary>依程式碼重算佔位符，保留已經設定好的預設值與說明。</summary>
    public void SyncPlaceholders()
    {
        var reconciled = SqlSnippetPlaceholders.Reconcile(
            Code,
            Placeholders.Select(item => item.ToPlaceholder()).ToArray());

        Placeholders.Clear();

        foreach (var placeholder in reconciled)
        {
            Placeholders.Add(new SqlSnippetPlaceholderDraft(placeholder));
        }
    }

    /// <summary>符合搜尋字；比對的是編輯中的內容，不是上次存檔的那一份。</summary>
    public bool Matches(SqlSnippetSearch search) => search.Matches(Shortcut, Title, Description);

    public SqlSnippet ToSnippet()
    {
        return new SqlSnippet(
            Shortcut.Trim(),
            Code,
            Title.Trim(),
            Description.Trim(),
            TriggerFollowUp,
            Placeholders.Select(item => item.ToPlaceholder()).ToArray(),
            Id,
            Category,
            IsDestructive,
            ExpansionMode,
            Positions);
    }

    public SqlSnippetConfigurationEntry ToEntry() =>
        new(ToSnippet(), IsBuiltIn, IsCustomized, IsDisabled, IsShadowed);

    public void Restore(SqlSnippet definition)
    {
        _id = definition.Id;
        Shortcut = definition.Shortcut;
        Title = definition.Title;
        Description = definition.Description;
        Code = definition.Code;
        TriggerFollowUp = definition.TriggerFollowUp;
        Category = definition.Category;
        IsDestructive = definition.IsDestructive;
        ExpansionMode = definition.ExpansionMode;
        Positions = definition.Positions;
        Placeholders.Clear();

        foreach (var placeholder in definition.Placeholders)
        {
            Placeholders.Add(new SqlSnippetPlaceholderDraft(placeholder));
        }

        IsDisabled = false;
        IsCustomized = false;
        Notify(nameof(Caption));
    }

    public void MakeCustomCopy()
    {
        _id = SqlSnippetIdentity.NewCustomId();
        IsBuiltIn = false;
        IsCustomized = false;
        IsDisabled = false;
        Notify(nameof(Caption));
    }

    /// <summary>切換內建片段的停用；改過的內容留著，重新啟用時不必重打。</summary>
    public void ToggleDisabled()
    {
        IsDisabled = !IsDisabled;
        RefreshCustomization();
    }

    /// <summary>重算內建片段算不算「已自訂」；自訂片段沒有這個狀態。</summary>
    public void RefreshCustomization()
    {
        if (IsBuiltIn && SqlSnippetDefaults.Current.TryGetById(Id, out var definition))
        {
            IsCustomized = IsDisabled || !SqlSnippetMerger.AreEquivalent(ToSnippet(), definition);
        }
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Notify(name);
        return true;
    }

    private void Notify(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>編輯中的一個佔位符。名稱由程式碼決定，只有預設值與說明可以改。</summary>
internal sealed class SqlSnippetPlaceholderDraft
{
    public SqlSnippetPlaceholderDraft(SqlSnippetPlaceholder placeholder)
    {
        Id = placeholder.Id;
        DefaultValue = placeholder.DefaultValue;
        ToolTip = placeholder.ToolTip;
    }

    public string Id { get; }

    public string DefaultValue { get; set; }

    public string ToolTip { get; set; }

    public SqlSnippetPlaceholder ToPlaceholder() => new(Id, DefaultValue ?? string.Empty, ToolTip ?? string.Empty);
}
