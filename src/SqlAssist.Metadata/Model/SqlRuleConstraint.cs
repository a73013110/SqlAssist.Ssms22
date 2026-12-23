using System;
using System.ComponentModel;

namespace SqlAssist.Metadata.Model;

/// <summary>
/// 檢查資料的條件約束：<c>CHECK</c> 與外來鍵。
/// </summary>
/// <remarks>
/// 兩種在目錄檢視上有同一組狀態，重建時也要寫同一組字（<c>WITH NOCHECK</c>、
/// <c>NOT FOR REPLICATION</c>、建完再停回去）。各自宣告的症狀是只有其中一種記得停用狀態，
/// 另一種重建出來變成啟用的。主索引鍵與唯一鍵沒有這些狀態，它們是索引。
/// </remarks>
public abstract class SqlRuleConstraint
{
    [Localizable(false)]
    private protected SqlRuleConstraint(string name, bool isDisabled, bool isNotForReplication, bool isSystemNamed)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("條件約束名稱不可為空。", nameof(name));
        }

        Name = name;
        IsDisabled = isDisabled;
        IsNotForReplication = isNotForReplication;
        IsSystemNamed = isSystemNamed;
    }

    public string Name { get; }

    /// <summary>
    /// 條件約束目前是停用的。
    /// </summary>
    /// <remarks>
    /// 一定要寫進指令碼。省略的話重建出來的資料表會開始擋掉來源允許的資料，
    /// 而那是在資料匯入到一半才發現的那種差異。
    /// </remarks>
    public bool IsDisabled { get; }

    public bool IsNotForReplication { get; }

    /// <summary>名稱是引擎自己配的（<c>CK__Loan__Status__2A4B</c> 這種）。</summary>
    public bool IsSystemNamed { get; }
}
