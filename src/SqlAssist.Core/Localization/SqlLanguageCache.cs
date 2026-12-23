using System;
using System.Threading;

namespace SqlAssist.Core.Localization;

/// <summary>依語言各留一份的延遲值：含譯文的目錄與資源用它快取。</summary>
/// <remarks>
/// 單一個 <see cref="Lazy{T}"/> 會把第一次取值當下的語言永久凍住，換語言之後清單與提示還是舊的；
/// 在 <see cref="SqlText.Changed"/> 時清掉則要每個快取各接一次事件。以語言為鍵各留一份，
/// 切換後下一次取值自然換成新語言，切回來也不必重建。語言只有兩三種，多留幾份的成本可以忽略。
/// 工廠不應丟例外：<see cref="Lazy{T}"/> 會把例外永久快取起來反覆重丟。
/// </remarks>
public sealed class SqlLanguageCache<T>
{
    private readonly Func<SqlLanguage, T> _factory;

    // 片語每個一份、總共幾千份，絕大多數從來不會被問到：Lazy 也等問到那個語言才建。
    private readonly Lazy<T>?[] _values = new Lazy<T>?[SqlLanguage.All.Count];

    public SqlLanguageCache(Func<SqlLanguage, T> factory)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    /// <summary><see cref="SqlText.Current"/> 那一份。</summary>
    public T Current => For(SqlText.Current);

    public T For(SqlLanguage language)
    {
        if (language is null)
        {
            throw new ArgumentNullException(nameof(language));
        }

        ref var slot = ref _values[language.Index];
        return (Volatile.Read(ref slot) ?? Create(ref slot, language)).Value;
    }

    private Lazy<T> Create(ref Lazy<T>? slot, SqlLanguage language)
    {
        // 工廠在那個語言的範圍裡執行：裡面取的產生文字（DataTypeText.Int）與參數給的語言一致，
        // 即使是從 For(其他語言) 進來的。
        var created = new Lazy<T>(() =>
        {
            using (SqlText.Use(language))
            {
                return _factory(language);
            }
        });

        return Interlocked.CompareExchange(ref slot, created, null) ?? created;
    }
}
