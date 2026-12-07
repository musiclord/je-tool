using JET.AuditCore;
using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// <see cref="FetchAllAsync"/> 讀出 <c>account_mapping</c> 的每一列，供工作底稿的「自動化工具-科目配對資訊」工作表使用。
/// 每個科目另帶一個「GL 有、TB 沒有」的旗標：科目編號出現在 <see cref="ValidationProcedures.CompletenessDiffCte"/>
/// 裡 not_in_tb = 1 的列時為真。這個旗標只用這一份 CTE 判斷，沒有另外寫一套條件。
/// SQLite 把旗標回成整數，用 GetInt64 讀。
/// <see cref="FetchTemplateRowsAsync"/> 用 <see cref="AccountMappingPopulationQuery"/> 讀出 GL 與 TB 出現過的可配對科目，
/// 供科目配對範本使用，不讀 <c>account_mapping</c>。
/// 科目數不多（實務上幾百個），所以兩個方法都不分頁，一次全部讀進來，依 account_number 升冪排序。
/// </summary>
public sealed class LocalAccountMappingExportRepository(ILocalProjectDatabase database)
    : IAccountMappingExportRepository
{
    public async Task<IReadOnlyList<AccountMappingExportRow>> FetchAllAsync(
        string projectId, string periodStart, string periodEnd, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(projectId, cancellationToken);
        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            ValidationProcedures.CompletenessDiffCte(database.Dialect) +
            $"""

            SELECT m.account_number,
                   m.account_name,
                   COALESCE(t.label, m.standardized_category),
                   CASE WHEN m.account_number IN (SELECT account_number FROM diff WHERE {ValidationProcedures.GlOnlyAccountPredicate})
                        THEN 1 ELSE 0 END AS not_in_tb
            FROM account_mapping m
            LEFT JOIN account_category t ON t.category_id = m.category_id
            ORDER BY m.account_number;
            """;
        var rows = new List<AccountMappingExportRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new AccountMappingExportRow(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3) != 0));
        }

        return rows;
    }

    public async Task<IReadOnlyList<AccountMappingTemplateRow>> FetchTemplateRowsAsync(
        string projectId, string periodStart, string periodEnd, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(projectId, cancellationToken);
        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        // 範本、科目清單與差異清單使用同一批可配對科目（排除空白科目編號），依 account_number 升冪排列。
        // 範本的名稱只取 TB 的名稱；TB 沒有名稱的科目由範本寫固定文字，不會帶入 GL 的名稱。
        command.CommandText =
            AccountMappingPopulationQuery.Cte("", database.Dialect, useTbAccountNames: true) +
            """

            SELECT account_number, account_name, not_in_tb
            FROM population
            ORDER BY account_number;
            """;
        var rows = new List<AccountMappingTemplateRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new AccountMappingTemplateRow(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                Convert.ToInt64(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture) != 0));
        }

        return rows;
    }
}
