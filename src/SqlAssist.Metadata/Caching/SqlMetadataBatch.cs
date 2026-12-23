using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Linq;
using System.Threading;

namespace SqlAssist.Metadata.Caching;

/// <summary>一次往返送出的幾條查詢，各自讀進自己那一份清單。</summary>
/// <remarks>
/// 一個物件的細節或結構要問四到六條，而它們一定一起要、任何一條失敗整份都不算數。
/// 一條一條問的話，延遲 30 毫秒的連線光是等就要多付一百多毫秒，查詢本身卻只要幾毫秒。
/// </remarks>
internal sealed class SqlMetadataBatch
{
    private readonly List<(string Text, Action<IDataRecord> Read)> _queries = new();

    public int Count => _queries.Count;

    /// <summary>加一條查詢；回傳的清單在 <see cref="Read"/> 之後才有內容。</summary>
    public List<T> Add<T>(string commandText, Func<IDataRecord, T> read)
    {
        var rows = new List<T>();
        _queries.Add((commandText, record => rows.Add(read(record))));
        return rows;
    }

    /// <param name="qualify">把每一條查詢各自改寫成打到目標目錄；<c>OPENQUERY</c> 一次只收得下一條。</param>
    public string Compose(Func<string, string> qualify) =>
        string.Join("\n", _queries.Select(query => qualify(query.Text)));

    [Localizable(false)]
    public void Read(IDataReader reader, CancellationToken cancellationToken)
    {
        for (var index = 0; index < _queries.Count; index++)
        {
            // 少一份結果就代表後面每一條都對錯了位置；安靜讀下去會把索引當成外來鍵。
            if (index > 0 && !reader.NextResult())
            {
                throw new InvalidOperationException($"第 {index + 1} 條查詢沒有結果集。");
            }

            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                _queries[index].Read(reader);
            }
        }
    }
}
