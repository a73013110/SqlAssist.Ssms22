using System;
using System.ComponentModel;
using System.Data;

namespace SqlAssist.Ssms22.Connections;

/// <summary>
/// 查詢視窗執行使用者 SQL 的那一條連線，此刻的樣子。
/// </summary>
/// <remarks>
/// 其他功能一律開自己的連線（<see cref="SsmsConnectionSource"/>），不碰這一條。例外只有一種：
/// <c>#</c> 開頭的暫存資料表只有建立它的連線看得到。SSMS 公開的服務每次都交回新建的連線，
/// 所以只能反射。拿不到就是這一輪不做。
///
/// 連線只借給 <see cref="Use{T}"/> 裡的那一段，不交出去：留在別處的參考遲早會在使用者的查詢
/// 跑到一半時被用到。那一段只在 UI 執行緒上跑，不關閉連線、不換資料庫。
/// </remarks>
internal readonly partial struct SqlWindowSession
{
    [Localizable(false)]
    private const string EditorTypeName =
        "Microsoft.SqlServer.Management.UI.VSIntegration.Editors.ScriptAndResultsEditorControl";

    [Localizable(false)]
    private const string ErrorsAsMessages = "FireInfoMessageEventOnUserErrors";

    private readonly IDbConnection? _connection;

    private SqlWindowSession(IDbConnection? connection, bool isBusy)
    {
        _connection = connection;
        IsBusy = isBusy;
    }

    /// <summary>正在執行查詢；這時候碰那條連線，出錯的會是使用者的查詢。</summary>
    public bool IsBusy { get; }

    /// <summary>
    /// 借連線跑一段；沒有視窗、沒有連線或同時連著多部伺服器時不跑，回 null。
    /// </summary>
    /// <remarks>
    /// SSMS 要連線把伺服器錯誤當成訊息發出來，不丟例外：寫錯的條件、等不到的鎖在這裡都會變成
    /// 「讀到 0 列」。借用期間改回丟例外，用完還原，否則使用者的查詢一出錯，後面的結果就不見了。
    /// </remarks>
    public T? Use<T>(Func<IDbConnection, T> run)
        where T : class
    {
        if (run is null) throw new ArgumentNullException(nameof(run));
        if (_connection is not { } connection) return null;

        var original = SsmsReflection.Property<bool>(connection, ErrorsAsMessages);
        if (original is null || !SsmsReflection.SetProperty(connection, ErrorsAsMessages, false)) return null;

        try
        {
            return run(connection);
        }
        finally
        {
            SsmsReflection.SetProperty(connection, ErrorsAsMessages, original.Value);
        }
    }

    /// <summary>從查詢視窗的控制項讀出連線與執行狀態。</summary>
    internal static SqlWindowSession Read(object editor)
    {
        switch (SsmsReflection.Property<bool>(editor, "IsExecuting"))
        {
            case true:
                return new SqlWindowSession(null, isBusy: true);

            // 讀不出是不是在執行（SSMS 改版）就不借：猜錯的代價是使用者的查詢失敗。
            case null:
                return default;
        }

        // 多伺服器查詢的連線把每一句送到每一台，它沒有「這一條連線上的」暫存資料表。
        return SsmsReflection.Field(editor, "m_connection") is IDbConnection { State: ConnectionState.Open } connection &&
               connection.GetType().Name == "SqlConnection"
            ? new SqlWindowSession(connection, isBusy: false)
            : default;
    }
}
