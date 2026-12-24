using System;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace SqlAssist.Ssms22.Connections;

/// <summary>由識別找出查詢視窗；只有這一半碰殼層服務。</summary>
internal readonly partial struct SqlWindowSession
{
    /// <summary>找出 <paramref name="moniker"/> 那個查詢視窗；認視窗的規則與 SSMS 自己的服務相同。</summary>
    public static SqlWindowSession Find(string? moniker)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (string.IsNullOrEmpty(moniker) ||
            Package.GetGlobalService(typeof(SVsUIShell)) is not IVsUIShell shell ||
            ErrorHandler.Failed(shell.GetDocumentWindowEnum(out var frames)) || frames is null)
        {
            return default;
        }

        var next = new IVsWindowFrame[1];

        while (frames.Next(1, next, out var fetched) == VSConstants.S_OK && fetched == 1)
        {
            // 上次開著、這次還沒點過的分頁不去叫醒：問它的內容會讓 SSMS 當場載入。
            if (ErrorHandler.Succeeded(next[0].GetProperty((int)__VSFPROPID6.VSFPROPID_PendingInitialization, out var pending)) &&
                pending is true)
            {
                continue;
            }

            if (ErrorHandler.Succeeded(next[0].GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out var view)) &&
                view is not null &&
                SsmsReflection.InheritsFrom(view.GetType(), EditorTypeName) &&
                string.Equals(SsmsReflection.Property(view, "Moniker") as string, moniker, StringComparison.Ordinal))
            {
                return Read(view);
            }
        }

        return default;
    }
}
