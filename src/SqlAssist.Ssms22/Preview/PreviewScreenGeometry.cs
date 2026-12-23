using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SqlAssist.Core.Preview;
using SqlAssist.Ssms22.UI;

namespace SqlAssist.Ssms22.Preview;

/// <summary>
/// 一個編輯器在螢幕上的幾何：DPI 換算、錨點在哪裡、預覽可以擺到哪裡。
/// </summary>
/// <remarks>
/// 只回答「在哪裡」，不決定擺法也不碰 Popup；擺法在 Core 的 <see cref="PreviewPlacementEngine"/> 與
/// <see cref="PreviewDragEngine"/>，顯示與去留在 <see cref="SqlPreviewPopupAgent"/>。
/// 進出這裡的 <see cref="PreviewRectangle"/> 一律是螢幕實體像素。
/// </remarks>
internal sealed class PreviewScreenGeometry
{
    /// <summary>與螢幕工作區邊緣留的距離（DIP）。</summary>
    private const double BoundsPadding = 4;

    private readonly IWpfTextView _view;

    /// <summary>一輪定位只查一次的 DPI 轉換；<see cref="RefreshDeviceTransforms"/> 說明為什麼要快取。</summary>
    private Matrix _toDevice = Matrix.Identity;

    private Matrix _fromDevice = Matrix.Identity;

    /// <summary>算出 <see cref="_documentColumnBottom"/> 時的編輯器矩形；沒變就沿用答案。</summary>
    private PreviewRectangle _documentColumnEditor;

    private double _documentColumnBottom;

    private bool _hasDocumentColumn;

    /// <summary>文件欄底界是誰算出來的；認錯了只會表現成「預覽矮了一截」，沒有別的徵兆。</summary>
    public string DocumentColumnSource { get; private set; } = "none";

    public PreviewScreenGeometry(IWpfTextView view) => _view = view;

    /// <summary>編輯器左上角的螢幕位置。</summary>
    public Point EditorOrigin => _view.VisualElement.PointToScreen(new Point(0, 0));

    /// <summary>錨點在螢幕上的矩形；整個捲出文字區時是 null。</summary>
    public PreviewRectangle? TryGetAnchorBounds(ITrackingSpan anchor)
    {
        var span = anchor.GetSpan(_view.TextSnapshot);
        Rect? textBounds = null;

        if (span.Length > 0)
        {
            var left = double.MaxValue;
            var top = double.MaxValue;
            var right = double.MinValue;
            var bottom = double.MinValue;

            foreach (var bound in _view.TextViewLines.GetNormalizedTextBounds(span))
            {
                left = Math.Min(left, bound.Left);
                top = Math.Min(top, bound.TextTop);
                right = Math.Max(right, bound.Right);
                bottom = Math.Max(bottom, bound.TextBottom);
            }

            var startLine = _view.TextViewLines.GetTextViewLineContainingBufferPosition(span.Start);
            if (startLine is not null)
            {
                var start = startLine.GetExtendedCharacterBounds(span.Start);
                if (start.Left < right &&
                    start.Left >= _view.ViewportLeft &&
                    start.Left < _view.ViewportRight)
                {
                    left = start.Left;
                }
            }

            if (left <= right)
            {
                textBounds = new Rect(left, top, right - left, bottom - top);
            }
        }
        else if (_view.TextViewLines.GetTextViewLineContainingBufferPosition(span.Start) is { } line)
        {
            var bound = line.GetExtendedCharacterBounds(span.Start);
            textBounds = new Rect(bound.Left, bound.TextTop, Math.Max(1, bound.Width), bound.TextHeight);
        }

        if (textBounds is not { } value)
        {
            return null;
        }

        value.Intersect(new Rect(
            _view.ViewportLeft,
            _view.ViewportTop,
            _view.ViewportWidth,
            _view.ViewportHeight));
        if (value.IsEmpty)
        {
            return null;
        }

        value.Offset(-_view.ViewportLeft, -_view.ViewportTop);
        return ToScreen(_view.VisualElement, value);
    }

    /// <summary>
    /// 水平範圍採文字編輯器；垂直範圍延伸到同一文件／主視窗底部，因此結果窗格
    /// 只會被預覽覆蓋，不會再把預覽偏好高度壓成文字 Viewport 的高度。
    /// </summary>
    public PreviewRectangle GetAvailableBounds(double screenX, double screenY)
    {
        var visual = _view.VisualElement;
        var editor = GetScreenBounds(visual);
        return ClampToWorkArea(
            editor.Left, editor.Top, editor.Right, ResolveDocumentColumnBottom(visual, editor), screenX, screenY);
    }

    /// <summary>把裝置座標的範圍收進某一點所在螢幕的工作區，四邊留下 <see cref="BoundsPadding"/>。</summary>
    private PreviewRectangle ClampToWorkArea(
        double left, double top, double right, double bottom, double screenX, double screenY)
    {
        if (NativeScreen.TryGetWorkArea(new Point(screenX, screenY)) is { } workArea)
        {
            var padding = ToDeviceSize(BoundsPadding, BoundsPadding);
            left = Math.Max(left, workArea.Left + padding.Width);
            top = Math.Max(top, workArea.Top + padding.Height);
            right = Math.Min(right, workArea.Right - padding.Width);
            bottom = Math.Min(bottom, workArea.Bottom - padding.Height);
        }

        return new PreviewRectangle(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    /// <summary>
    /// 釘住的窗可以擺到哪裡：編輯器所在的整個 SSMS 視窗（含物件總管與底部工具窗），收進螢幕工作區。
    /// </summary>
    /// <remarks>
    /// 錨在名稱上的預覽限在文件欄，是因為它不該蓋住使用者沒叫它蓋的東西；釘住的是使用者自己擺的，
    /// 擺到物件總管上面正是常見的用法。再往外（別的螢幕、別的程式上面）就交給「移到工具視窗」：
    /// Popup 屬於編輯器，跨出 SSMS 視窗的那一塊在編輯器被遮住或縮小時會懸在半空中。
    /// </remarks>
    public PreviewRectangle GetPinnedBounds(Window? hostWindow, double screenX, double screenY)
    {
        var host = hostWindow ?? SsmsWindows.WindowOf(_view.VisualElement);
        if (host?.Content is not FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 } client)
        {
            return GetAvailableBounds(screenX, screenY);
        }

        var bounds = GetScreenBounds(client);
        return ClampToWorkArea(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, screenX, screenY);
    }

    /// <summary>
    /// 查詢文件欄的底界，也就是「預覽可以蓋到哪裡」——含同一份文件的結果窗格。
    /// </summary>
    /// <remarks>
    /// 這件事要爬一次 WPF 祖先樹，跨不過 HWND 邊界時還要再走一段 Win32 迴圈，
    /// 而答案只有在編輯器本身換大小或重新分割時才會變。定位則是每一次捲動、
    /// 每一個按鍵都要跑一輪，所以用編輯器矩形當鍵快取：矩形沒變就沿用上一次的答案。
    /// </remarks>
    private double ResolveDocumentColumnBottom(FrameworkElement visual, PreviewRectangle editor)
    {
        if (_hasDocumentColumn && _documentColumnEditor == editor)
        {
            return _documentColumnBottom;
        }

        // 比對邊界一律用含裝飾邊的編輯器控制項，不能用文字 Viewport：後者的左界不含
        // 中斷點欄、行號欄與變更欄，右界不含捲軸，加起來超過任何合理容忍值，於是
        // 每一個祖先都被判成不是同一欄，文件欄永遠找不到——症狀就是查詢一有結果，
        // 預覽的底就卡在文字區底部，蓋不到結果窗格。
        var chrome = ResolveEditorChrome(visual);
        var hasChrome = !ReferenceEquals(chrome, visual);
        var column = hasChrome ? GetScreenBounds(chrome) : editor;
        var left = column.Left;
        var top = column.Top;
        var right = column.Right;
        var columnBottom = Math.Max(column.Bottom, editor.Bottom);
        var bottom = editor.Bottom;

        // 找得到編輯器控制項時左右界已經吻合，只需容忍邊框與 DPI 捨入；認不出來時
        // 基準退回文字 Viewport，容忍值就得放到整條左側裝飾邊之外。
        var toleranceUnits = hasChrome ? 24 : 96;
        var ancestorTolerance = ToDeviceSize(toleranceUnits, toleranceUnits);
        var expandedByWpfParent = false;
        var minimumUsefulExpansion = Math.Max(8, ancestorTolerance.Height / 2);
        DocumentColumnSource = hasChrome ? "none/chrome" : "none/view";

        for (DependencyObject? current = VisualTreeHelper.GetParent(chrome);
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            // Window 及其殼層子樹可能涵蓋 Output／狀態列，不能當成查詢文件欄。
            if (current is Window)
            {
                break;
            }

            if (current is not FrameworkElement element ||
                element.ActualWidth <= 0 ||
                element.ActualHeight <= 0)
            {
                continue;
            }

            var ancestor = GetScreenBounds(element);

            // 只接受完整涵蓋查詢編輯器寬度的祖先，避免把相鄰工具視窗算進可用區。
            var sameDocumentColumn =
                Math.Abs(ancestor.Left - left) <= ancestorTolerance.Width &&
                Math.Abs(ancestor.Right - right) <= ancestorTolerance.Width &&
                Math.Abs(ancestor.Top - top) <= ancestorTolerance.Height;
            if (sameDocumentColumn &&
                ancestor.Bottom > columnBottom + minimumUsefulExpansion)
            {
                bottom = Math.Max(bottom, ancestor.Bottom);
                expandedByWpfParent = true;
                DocumentColumnSource = "wpf";

                // 最近一個向下擴張的同欄父容器就是 editor/results splitter；不再爬到 Shell root。
                break;
            }
        }

        var columnBounds = new Rect(left, top, right - left, columnBottom - top);
        if (!expandedByWpfParent &&
            NativeScreen.TryGetDocumentColumnBottom(
                visual,
                columnBounds,
                ancestorTolerance.Width) is { } nativeBottom)
        {
            bottom = Math.Max(bottom, nativeBottom);
            DocumentColumnSource = "win32";
        }

        _documentColumnEditor = editor;
        _documentColumnBottom = bottom;
        _hasDocumentColumn = true;
        return bottom;
    }

    /// <summary>
    /// 含中斷點欄、行號欄與捲軸的編輯器控制項；認不出來時回傳原本的文字 Viewport。
    /// </summary>
    /// <remarks>
    /// 這裡刻意找實作 <see cref="IWpfTextViewHost"/> 的那一層，而不是數幾層祖先或比對
    /// 型別名稱：編輯器的內部視覺結構會隨版本增減層數，而這個介面是公開契約。
    /// </remarks>
    private static FrameworkElement ResolveEditorChrome(FrameworkElement visual)
    {
        for (DependencyObject? current = VisualTreeHelper.GetParent(visual);
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is Window)
            {
                break;
            }

            if (current is FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 } element &&
                current is IWpfTextViewHost)
            {
                return element;
            }
        }

        return visual;
    }

    private static PreviewRectangle GetScreenBounds(FrameworkElement element) =>
        ToScreen(element, new Rect(0, 0, Math.Max(1, element.ActualWidth), Math.Max(1, element.ActualHeight)));

    /// <summary>元素座標的矩形換成螢幕實體像素；右到左的版面兩個角會對調，所以取兩角的範圍。</summary>
    private static PreviewRectangle ToScreen(FrameworkElement element, Rect bounds)
    {
        var screen = new Rect(element.PointToScreen(bounds.TopLeft), element.PointToScreen(bounds.BottomRight));
        return new PreviewRectangle(screen.Left, screen.Top, Math.Max(1, screen.Width), Math.Max(1, screen.Height));
    }

    /// <summary>螢幕實體像素的矩形換成以編輯器左上角為基準的 DIP；釘住的位置這樣記。</summary>
    public Rect ToEditorRect(PreviewRectangle screen)
    {
        var topLeft = _view.VisualElement.PointFromScreen(new Point(screen.Left, screen.Top));
        var size = ToLogicalSize(screen.Width, screen.Height);
        return new Rect(topLeft, size);
    }

    /// <summary><see cref="ToEditorRect"/> 的反向。</summary>
    public PreviewRectangle FromEditorRect(Rect editor)
    {
        var topLeft = _view.VisualElement.PointToScreen(editor.TopLeft);
        var size = ToDeviceSize(editor.Width, editor.Height);
        return new PreviewRectangle(topLeft.X, topLeft.Y, size.Width, size.Height);
    }

    /// <summary>
    /// 取一次 DIP 與實體像素的轉換矩陣，供這一輪定位重複使用。
    /// </summary>
    /// <remarks>
    /// 一次定位會換算七、八回，每回都重查 <see cref="PresentationSource.FromVisual"/>
    /// 等於在每一次捲動與每一個按鍵上重走同一段視覺樹。DPI 只有在視窗換螢幕或系統
    /// 縮放改變時才會變，而那兩件事都會先觸發一次版面重算，也就一定會先走到這裡。
    /// </remarks>
    public void RefreshDeviceTransforms()
    {
        _toDevice = NativeScreen.GetTransformToDevice(_view.VisualElement);
        _fromDevice = NativeScreen.GetTransformFromDevice(_view.VisualElement);
    }

    public Size ToDeviceSize(double width, double height) => Transform(_toDevice, width, height);

    public Size ToLogicalSize(double width, double height) => Transform(_fromDevice, width, height);

    private static Size Transform(Matrix matrix, double width, double height)
    {
        var vector = matrix.Transform(new Vector(width, height));
        return new Size(Math.Abs(vector.X), Math.Abs(vector.Y));
    }
}
