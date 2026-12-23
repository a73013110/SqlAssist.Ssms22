using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace SqlAssist.Ssms22.UI;

/// <summary>
/// 一個列操作的外觀；清單列、快捷選單與預覽工具列都從各功能的 <c>All</c> 建立，三處不會漏掉或順序不一。
/// </summary>
/// <remarks>
/// 名稱、提示與可用性隨列而變時給的是<b>繫結路徑</b>，不在建立按鈕的地方判斷：樣板是每一列共用的一份，
/// 而「做不做得到」是每一列自己的事。各處各判斷一次的症狀是快捷選單上那一項已經變灰，
/// 停駐時的同一顆卻按得下去。
///
/// 每一種清單各有自己的子型別與 <c>All</c>，不併成一份：能做的事不一樣，併起來就得在每一個操作上
/// 多掛一個「這一種列適不適用」。
/// </remarks>
internal abstract class SqlRowCommand
{
    private readonly Func<string> _label;

    protected SqlRowCommand(object tag, SqlIcon icon, Func<string> label)
    {
        Tag = tag;
        Icon = icon;
        _label = label;
    }

    /// <summary>按鈕的 Tag：清單以它派送，不拿圖示或文字當識別。</summary>
    public object Tag { get; }

    public SqlIcon Icon { get; }

    /// <summary>固定的名稱；<see cref="LabelPath"/> 存在時是還沒有列可讀的那一刻用的。</summary>
    public string Label => _label();

    /// <summary>名稱隨列而變時讀這一列的哪一個屬性；null 表示一律是 <see cref="Label"/>。</summary>
    public string? LabelPath { get; init; }

    /// <summary>按鈕的提示讀這一列的哪一個屬性；null 表示提示就是名稱。</summary>
    public string? ToolTipPath { get; init; }

    /// <summary>按鈕的可用性讀這一列的哪一個屬性；null 表示一律可用。變灰而不收起，圖示的位置才不隨列變。</summary>
    public string? AvailabilityPath { get; init; }

    /// <summary>這一列的主要動作；窄版只留它，其餘收進 overflow。預覽工具列上只換靜止底色，位置不動。</summary>
    public bool IsPrimary { get; init; }

    /// <summary>與前一組操作之間畫分隔線；線跟著這一顆收起。</summary>
    public bool IsSeparated { get; init; }

    /// <summary>停駐與按下的語意色；只有需要警示或明確歸類的操作離開中性色。</summary>
    public SqlActionTone Tone { get; init; }
}

/// <inheritdoc cref="SqlRowCommand"/>
internal abstract class SqlRowCommand<TAction> : SqlRowCommand where TAction : struct, Enum
{
    protected SqlRowCommand(TAction action, SqlIcon icon, Func<string> label) : base(action, icon, label) => Action = action;

    public TAction Action { get; }

    [Localizable(false)]
    protected static TCommand Find<TCommand>(IReadOnlyList<TCommand> commands, TAction action) where TCommand : SqlRowCommand<TAction>
    {
        foreach (var command in commands) if (EqualityComparer<TAction>.Default.Equals(command.Action, action)) return command;
        throw new ArgumentOutOfRangeException(nameof(action), action, "沒有這個列操作。");
    }
}
