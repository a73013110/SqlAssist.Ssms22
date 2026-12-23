using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.VisualStudio.Imaging;
using SqlAssist.Core.Completion;
using SqlAssist.Metadata.Formatting;
using SqlAssist.Metadata.Model;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 結構預覽的抬頭：名稱、膠囊、寫法與說明，右上角留一格給宿主的工具。
/// </summary>
internal sealed class SqlStructureHeader : DockPanel
{
    private readonly TextBlock _title;
    private readonly CrispImage _kindIcon;
    private readonly SqlPill _kindPill;
    private readonly SqlPill _keyPill;
    private readonly SqlPill _pendingPill;
    private readonly SqlPill _failurePill;
    private readonly TextBlock _signature;
    private readonly TextBlock _description;

    /// <summary>名稱底下那幾行的展開箭頭；有東西收著才出現。</summary>
    private readonly Button _leadToggle;

    /// <summary>
    /// 寫法與說明要不要整段攤開；所有預覽共用，這次開過下次還是開著。
    /// </summary>
    /// <remarks>
    /// 跟著人走而不是跟著內容走：看 MERGE 時攤開的人，換到 CONVERT 多半也要看完整寫法；
    /// 每換一項就收回去，等於每一次都要再按一次。
    /// </remarks>
    private static bool _leadExpanded;

    /// <summary>完整的寫法；收著時畫面上只有第一行。</summary>
    private string _signatureText = string.Empty;

    private readonly SqlPill[] _pills;

    /// <summary>右上角留給宿主的那一格。</summary>
    private readonly ContentControl _tools;

    public SqlStructureHeader()
    {
        _title = new TextBlock
        {
            FontFamily = SqlAssistChrome.InterfaceFont,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        }.WithTheme(TextBlock.ForegroundProperty, ThemeBrush.ListForeground);
        _title.SetBinding(ToolTipProperty,
            new Binding(nameof(TextBlock.Text)) { Source = _title });

        // 抬頭只有一列：名稱後面接幾顆膠囊，順序與 SQL Search 清單列相同（名稱 → 種類 →
        // 次要標記）。種類、主索引鍵與載入狀態原本是名稱底下一整行淡色字，而規模數字
        // 已經寫在分頁標籤上——那一行留著只是把同一件事說兩次，還多佔一列。
        _kindIcon = PreviewChrome.CreateObjectIcon();
        _kindPill = new SqlPill(_kindIcon);

        // 主索引鍵是這個視窗唯一的強調色：它回答「這張表靠什麼認一筆」，而且只列欄名，
        // 排序方向要看的人到索引分頁去看——總覽裡的 ASC 是每一次都在的雜訊。
        _keyPill = new SqlPill(SqlIcon.PrimaryKey);

        _pendingPill = new SqlPill();

        // 第四層查詢失敗時底下每一頁都會說謊：沒有索引、沒有外來鍵、「沒有主索引鍵」
        // ——那全是空清單，不是答案。這一顆同時是使用者唯一看得到的線索。
        _failurePill = new SqlPill(SqlIcon.Warning)
        {
            Text = PreviewText.LoadFailedPill,
            ToolTip = PreviewText.LoadFailedToolTip
        };

        var pills = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(SqlAssistChrome.Spacing.Group, 0, 0, 0)
        };

        _pills = new[] { _kindPill, _keyPill, _pendingPill, _failurePill };
        foreach (var pill in _pills)
        {
            pill.Margin = new Thickness(0, 0, SqlAssistChrome.Spacing.Tight, 0);
            pill.MaxWidth = 280;
            pill.Visibility = Visibility.Collapsed;
            pills.Children.Add(pill);
        }

        // 靠左而且膠囊先停：整列只量自己的寬度，放得下時膠囊緊跟在名稱後面；
        // 放不下時讓的是可以省略的名稱，膠囊不被擠出這一列。
        var titleRow = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
        SetDock(pills, Dock.Right);
        titleRow.Children.Add(pills);
        titleRow.Children.Add(_title);

        // 內建名稱的簽章自己一行：那是使用者開這個視窗時第一個要看的東西。
        _signature = SqlAssistChrome.CreateMetadataText(string.Empty, SqlAssistChrome.DefaultMetrics);
        _signature.Margin = new Thickness(0, 4, 0, 0);
        _signature.Visibility = Visibility.Collapsed;

        // 資料表描述排在名稱底下：那是使用者自己寫的一句話，膠囊說不出來。
        // 沒有掛說明時整列收掉，不留一條空白撐高標題。
        _description = SqlAssistChrome.CreateMetadataText(string.Empty, SqlAssistChrome.DefaultMetrics);
        _description.Margin = new Thickness(0, 3, 0, 0);
        _description.Visibility = Visibility.Collapsed;

        // 一個「更多／收起」管寫法與說明兩段：MERGE 的寫法有七行，平常攤開就把分頁擠到視窗下半。
        // 收著時每段一行、全文在 Tooltip，要讀的人按一下攤開。它貼在這兩段最後一行的尾端，就是字被
        // 截斷的地方；兩段各一個的話，抬頭多兩個按鈕卻只是同一件事。
        _leadToggle = SqlAssistChrome.CreateLinkButton(PreviewText.LeadMore);
        _leadToggle.Focusable = false;
        _leadToggle.VerticalAlignment = VerticalAlignment.Bottom;
        _leadToggle.Margin = new Thickness(SqlAssistChrome.Spacing.Tight, 0, 0, 0);
        _leadToggle.Visibility = Visibility.Collapsed;
        _leadToggle.Click += (_, _) => SqlAssistPlatformGuard.Run("切換預覽抬頭的展開", () =>
        {
            _leadExpanded = !_leadExpanded;
            ApplyLead();
        });

        // 寫法與說明疊成一欄，「更多／收起」自成一欄靠底：不論收著或攤開，它都接在最後一行後面，
        // 而字讓出它的寬度，截斷的省略號不會壓在它底下。
        var leadText = new StackPanel();
        leadText.Children.Add(_signature);
        leadText.Children.Add(_description);
        var lead = new Grid();
        lead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_leadToggle, 1);
        lead.Children.Add(leadText);
        lead.Children.Add(_leadToggle);

        // 放不放得下一行要看這一欄的寬度：視窗縮放、連結出現或收掉時都重新判斷一次。
        leadText.SizeChanged += (_, eventArgs) =>
        {
            if (eventArgs.WidthChanged)
            {
                SqlAssistPlatformGuard.Run("重新判斷預覽抬頭是否收著內容", UpdateLeadToggle);
            }
        };

        var headerText = new StackPanel();
        headerText.Children.Add(titleRow);
        headerText.Children.Add(lead);

        // 抬頭右側留一格給宿主：浮動預覽放圖釘、移到工具視窗與關閉，工具視窗什麼都不放。
        // 按鈕不在這裡建，因為那幾顆回答的是「這扇窗怎麼收」，而那只有宿主知道。
        _tools = new ContentControl
        {
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(SqlAssistChrome.Spacing.Group, -4, 0, 0)
        };

        // 透明底色：抬頭的空白處也要接得到按下，浮動預覽靠它拖抬頭搬動。
        Margin = new Thickness(16, 12, 10, 10);
        LastChildFill = true;
        Background = Brushes.Transparent;
        SetDock(_tools, Dock.Right);
        Children.Add(_tools);
        Children.Add(headerText);
        ApplyMetrics(SqlAssistChrome.DefaultMetrics);
    }

    /// <summary>宿主工具（圖釘、移到工具視窗、關閉）；null 是不放。</summary>
    public UIElement? Tools
    {
        get => _tools.Content as UIElement;
        set => _tools.Content = value;
    }

    /// <summary>
    /// 一個資料庫物件：種類膠囊與限定名稱。
    /// </summary>
    /// <remarks>
    /// 每一條填內容的路都要呼叫，包括快取命中、沒有先換目標的那一條：漏了的話標題停在上一個
    /// 物件上——畫面出現「標題是同義字、內容是資料表」。
    /// </remarks>
    public void ShowObject(SqlObjectInfo objectInfo)
    {
        SetKind(SqlIcons.GetMoniker(objectInfo.Kind), objectInfo.Kind.ToDisplayName(),
            SqlIcons.GetImageElement(objectInfo.Kind).AutomationName);

        _title.Inlines.Clear();

        // 指令碼自己宣告的名稱沒有結構描述，那時整段前綴都不寫：[].[#TempTest]
        // 宣稱有一個叫空字串的結構描述，而 [dbo].[@rows] 連文法都不成立。
        if (objectInfo.SchemaPrefix is { Length: > 0 } prefix)
        {
            _title.Inlines.Add(new Run(prefix)
                .WithTheme(Run.ForegroundProperty, ThemeBrush.DimForeground));
        }

        _title.Inlines.Add(new Run(objectInfo.QuotedName)
        {
            FontWeight = FontWeights.SemiBold
        });
    }

    /// <summary>種類膠囊：圖示與種類文字一起出現，辨識不只靠圖示。</summary>
    private void SetKind(Microsoft.VisualStudio.Imaging.Interop.ImageMoniker moniker, string name, string? automationName)
    {
        _kindIcon.Moniker = moniker;
        AutomationProperties.SetName(_kindIcon, automationName ?? name);
        _kindPill.Text = name;
        _kindPill.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 種類以外的那幾顆膠囊。
    /// </summary>
    /// <param name="primaryKey">主索引鍵的欄名；null 表示這一次不談主索引鍵。</param>
    /// <param name="noPrimaryKey">資料表確定沒有主索引鍵；那是一件值得說的事（堆積表）。</param>
    /// <param name="pending">還在載入的那一段；null 表示沒有東西在等。</param>
    public void ShowPills(string? primaryKey = null, bool noPrimaryKey = false, string? pending = null, bool failed = false)
    {
        if (primaryKey is not null)
        {
            _keyPill.Text = primaryKey;
            _keyPill.ToolTip = PreviewText.PrimaryKeyToolTip(primaryKey);
            _keyPill.Tone = SqlPillTone.Accent;
        }
        else if (noPrimaryKey)
        {
            _keyPill.Text = PreviewText.NoPrimaryKey;
            _keyPill.ToolTip = null;
            _keyPill.Tone = SqlPillTone.Neutral;
        }

        _keyPill.Visibility = SqlAssistChrome.VisibleWhen(primaryKey is not null || noPrimaryKey);
        _pendingPill.Text = pending ?? string.Empty;
        _pendingPill.Visibility = SqlAssistChrome.VisibleWhen(pending is not null);
        _failurePill.Visibility = SqlAssistChrome.VisibleWhen(failed);
    }

    /// <summary>手上就有的一份說明：圖示與種類文字與滑鼠停留提示共用同一份對照。</summary>
    /// <remarks>
    /// 對照在 <c>SqlBuiltInKinds</c> 與 <see cref="SqlIcons"/>；兩個表面畫的是同一個名稱，
    /// 分成兩份的症狀是改了一邊另一邊沒改。
    /// </remarks>
    public void ShowDocument(string title, SuggestionKind kind, string kindName)
    {
        SetKind(SqlIcons.GetMoniker(kind), kindName, SqlIcons.GetImageElement(kind).AutomationName);
        ShowPills();
        _title.Inlines.Clear();
        _title.Inlines.Add(new Run(title) { FontWeight = FontWeights.SemiBold });
    }

    /// <summary>沒有物件語意的訊息；不顯示種類膠囊，避免誤認為未知種類的物件。</summary>
    public void ShowMessage(string title)
    {
        _kindPill.Visibility = Visibility.Collapsed;
        ShowPills();
        _title.Inlines.Clear();
        _title.Inlines.Add(new Run(title));
    }

    public void ApplyMetrics(SqlAssistChrome.Metrics metrics)
    {
        _title.FontSize = metrics.Title;
        _signature.FontSize = metrics.Caption;
        _description.FontSize = metrics.Caption;
        _leadToggle.FontSize = metrics.Caption;

        foreach (var pill in _pills)
        {
            pill.TextSize = metrics.Caption;
        }

        // 字變大，放得下一行的說明可能就放不下了。
        UpdateLeadToggle();
    }

    /// <summary>標題底下的寫法與說明；沒有的那一段整列收掉。</summary>
    /// <remarks>
    /// 收斂空白走 <see cref="SqlDescriptionText"/>：說明是使用者自己打進
    /// <c>sp_addextendedproperty</c> 的字串，帶換行的那一段會把這一行撐成好幾行，
    /// 而標題列的高度是浮動視窗量出來的。要讀全文的人攤開（<see cref="ApplyLead"/>）或看 Tooltip。
    /// </remarks>
    /// <param name="signature">完整的寫法，可以有好幾行；資料庫物件沒有，傳空字串。</param>
    public void SetLead(string signature, string? description)
    {
        _signatureText = signature;
        var text = SqlDescriptionText.Collapse(description);
        _description.Text = text ?? string.Empty;
        _description.Visibility = SqlAssistChrome.VisibleWhen(text is not null);
        ApplyLead();
    }

    /// <summary>
    /// 照目前的展開狀態畫寫法與說明：收著時每段一行、全文在 Tooltip，攤開時整段換行顯示。
    /// </summary>
    private void ApplyLead()
    {
        var expanded = _leadExpanded;
        var newline = _signatureText.IndexOf('\n');

        // 收著時寫法只留第一行，後面接省略號說還有：第一行本身放得下時，裁切的省略號不會出現。
        _signature.Text = expanded || newline < 0
            ? _signatureText
            : _signatureText.Substring(0, newline).TrimEnd('\r') + " …";
        _signature.Visibility = SqlAssistChrome.VisibleWhen(_signatureText.Length > 0);

        foreach (var (block, full) in new[] { (_signature, _signatureText), (_description, _description.Text) })
        {
            block.TextWrapping = expanded ? TextWrapping.Wrap : TextWrapping.NoWrap;
            block.TextTrimming = expanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;
            block.ToolTip = expanded || full.Length == 0 ? null : full;
        }

        var text = expanded ? PreviewText.LeadLess : PreviewText.LeadMore;
        var help = expanded ? PreviewText.LeadCollapse : PreviewText.LeadExpand;
        _leadToggle.Content = text;
        _leadToggle.ToolTip = help;
        AutomationProperties.SetName(_leadToggle, text);
        AutomationProperties.SetHelpText(_leadToggle, help);
        UpdateLeadToggle();
    }

    /// <summary>
    /// 「更多／收起」只在有東西收著時出現：寫法不只一行，或寫法、說明有一段放不進一行。
    /// </summary>
    /// <remarks>
    /// 一律顯示的話，一行就寫完的 <c>smallint</c> 後面也跟著一個按了沒反應的「更多」。放不放得下看的是
    /// 單行寬度，與目前收著還是攤開無關，所以攤開之後「收起」還在。量的是扣掉連結之後的欄寬：
    /// 連結出現讓欄變窄只會更放不下，收掉讓欄變寬的前提是本來就放得下，所以不會出現一顯一藏的來回。
    /// </remarks>
    private void UpdateLeadToggle()
    {
        var hidden = _signatureText.IndexOf('\n') >= 0 ||
            Overflows(_signature, _signatureText) ||
            Overflows(_description, _description.Text);
        _leadToggle.Visibility = SqlAssistChrome.VisibleWhen(hidden);
    }

    /// <summary>這段文字排成一行時比這一格寬；還沒排過版（寬度 0）時先當作放得下，排好之後會再問一次。</summary>
    private static bool Overflows(TextBlock block, string text)
    {
        if (text.Length == 0 || block.Visibility != Visibility.Visible || block.ActualWidth <= 0)
        {
            return false;
        }

        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            block.FlowDirection,
            new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch),
            block.FontSize,
            Brushes.Black,
            VisualTreeHelper.GetDpi(block).PixelsPerDip);

        return formatted.WidthIncludingTrailingWhitespace > block.ActualWidth + 0.5;
    }
}
