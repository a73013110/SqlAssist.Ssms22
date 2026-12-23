using System;
using System.Collections.Generic;
using SqlAssist.Core.Completion;
using SqlAssist.Metadata.Model;

namespace SqlAssist.Metadata.Querying;

/// <summary>
/// 目錄物件的名冊：每一種 <see cref="SqlCatalogEntity"/> 的名稱向哪一條查詢要。
/// </summary>
/// <remarks>
/// 種類、範圍與位置在 Core 的 <see cref="SqlCatalogEntity"/>；這裡只放中繼資料層才有的東西：查詢本身，
/// 或第一層快照裡已經有的那一份（結構描述、資料庫）。每一條只回一欄名稱、照名稱排好。
///
/// 每一條都是目錄檢視，看不到的列由伺服器依權限濾掉（沒有 VIEW DEFINITION 的登入看到的是自己那幾列），
/// 不是錯誤；真的查不了（檢視在這一版還沒有、權限整個被拒）由目錄的降級接住，那一格只剩片語的字。
/// 2016 才有的檢視先問 <c>sys.all_views</c>，與時區名單同一條：舊版是一份成功的空名單，不是每一次都失敗的降級。
/// 系統自己的主體與金鑰（<c>##MS_…##</c>、<c>sys</c>、<c>INFORMATION_SCHEMA</c>）寫不進 ALTER、DROP，不列。
/// </remarks>
public sealed class SqlCatalogEntityQuery
{
    private const string Principals = "('S', 'U', 'G', 'E', 'X', 'C', 'K')";

    private static readonly Dictionary<SqlCatalogEntity, SqlCatalogEntityQuery> Queries = new()
    {
        [SqlCatalogEntity.Login] = From("sys.server_principals", $"type IN {Principals} AND name NOT LIKE N'##%'"),
        [SqlCatalogEntity.ServerRole] = From("sys.server_principals", "type = 'R'"),
        [SqlCatalogEntity.Credential] = From("sys.credentials"),
        [SqlCatalogEntity.Endpoint] = From("sys.endpoints"),
        [SqlCatalogEntity.EventSession] = From("sys.server_event_sessions"),
        [SqlCatalogEntity.ServerAudit] = From("sys.server_audits"),
        [SqlCatalogEntity.ServerAuditSpecification] = From("sys.server_audit_specifications"),
        [SqlCatalogEntity.Database] = Snapshot(snapshot => snapshot.Databases),
        [SqlCatalogEntity.User] = From(
            "sys.database_principals", $"type IN {Principals} AND name NOT IN (N'sys', N'INFORMATION_SCHEMA') AND name NOT LIKE N'##%'"),
        [SqlCatalogEntity.Role] = From("sys.database_principals", "type = 'R'"),
        [SqlCatalogEntity.ApplicationRole] = From("sys.database_principals", "type = 'A'"),

        // DROP SCHEMA 要的多半正是空的那一個，取完整名單，不是建議清單用的 SchemasWithObjects。
        [SqlCatalogEntity.Schema] = Snapshot(snapshot => snapshot.Schemas),
        [SqlCatalogEntity.Certificate] = From("sys.certificates", "name NOT LIKE N'##%'"),
        [SqlCatalogEntity.AsymmetricKey] = From("sys.asymmetric_keys", "name NOT LIKE N'##%'"),
        [SqlCatalogEntity.SymmetricKey] = From("sys.symmetric_keys", "name NOT LIKE N'##%'"),
        [SqlCatalogEntity.DatabaseScopedCredential] = FromSince2016("database_scoped_credentials"),
        [SqlCatalogEntity.DatabaseAuditSpecification] = From("sys.database_audit_specifications"),
        [SqlCatalogEntity.PartitionFunction] = From("sys.partition_functions"),
        [SqlCatalogEntity.PartitionScheme] = From("sys.partition_schemes"),
        [SqlCatalogEntity.FulltextCatalog] = From("sys.fulltext_catalogs"),
        [SqlCatalogEntity.Assembly] = From("sys.assemblies", "is_user_defined = 1"),
        [SqlCatalogEntity.ExternalDataSource] = FromSince2016("external_data_sources"),
        [SqlCatalogEntity.ExternalFileFormat] = FromSince2016("external_file_formats"),

        // Service Broker：系統的合約、訊息類型與服務（DEFAULT、事件通知的那一組）照列，ON CONTRACT、CREATE SERVICE 的合約清單引用得到；
        // 系統佇列只給 Service Broker 自己用，不列。
        [SqlCatalogEntity.Queue] = From("sys.service_queues", "is_ms_shipped = 0"),
        [SqlCatalogEntity.Service] = From("sys.services"),
        [SqlCatalogEntity.Contract] = From("sys.service_contracts"),
        [SqlCatalogEntity.MessageType] = From("sys.service_message_types"),
        [SqlCatalogEntity.Route] = From("sys.routes"),
        [SqlCatalogEntity.RemoteServiceBinding] = From("sys.remote_service_bindings"),
        [SqlCatalogEntity.BrokerPriority] = From("sys.conversation_priorities"),
    };

    private SqlCatalogEntityQuery(string? text, Func<SqlDatabaseSnapshot, IReadOnlyList<string>>? fromSnapshot)
    {
        Text = text;
        FromSnapshot = fromSnapshot;
    }

    /// <summary>查詢；名稱已在第一層快照裡的那幾種是 <c>null</c>。</summary>
    public string? Text { get; }

    /// <summary>從第一層快照取名稱；要另外查詢的是 <c>null</c>。</summary>
    public Func<SqlDatabaseSnapshot, IReadOnlyList<string>>? FromSnapshot { get; }

    public static SqlCatalogEntityQuery For(SqlCatalogEntity entity)
    {
        if (entity is null)
        {
            throw new ArgumentNullException(nameof(entity));
        }

        return Queries.TryGetValue(entity, out var query)
            ? query
            : throw new ArgumentOutOfRangeException(nameof(entity), entity.Kind, null);
    }

    private static SqlCatalogEntityQuery From(string view, string? condition = null) => new(
        $"SELECT name FROM {view}{(condition is null ? "" : " WHERE " + condition)} ORDER BY name;", null);

    private static SqlCatalogEntityQuery Snapshot(Func<SqlDatabaseSnapshot, IReadOnlyList<string>> select) => new(null, select);

    /// <summary>SQL Server 2016 才有的目錄檢視：這一版沒有時是一份成功的空名單。</summary>
    private static SqlCatalogEntityQuery FromSince2016(string view) => new($@"
IF EXISTS (SELECT 1 FROM sys.all_views AS v WHERE v.name = N'{view}' AND v.schema_id = 4)
    EXEC (N'SELECT name FROM sys.{view} ORDER BY name;');", null);
}
