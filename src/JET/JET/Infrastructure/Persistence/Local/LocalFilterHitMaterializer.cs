using JET.AuditCore;
using JET.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JET.Infrastructure;

/// <summary>
/// 結果過期後重算已儲存情境，這是本機資料庫的實作。命中與符合第幾組第幾條的寫法和儲存情境共用
/// <see cref="FilterHitInsertSql"/>，這個類別只負責連線、交易與清除範圍。
/// 全案重算在同一個交易裡替換全部結果。只重算所選情境時，只替換這些情境的結果，也不清除全案的過期標記。
/// </summary>
public sealed class LocalFilterHitMaterializer(ILocalProjectDatabase database, ILogger<LocalFilterHitMaterializer>? logger = null)
    : IFilterHitMaterializer
{
    private readonly string _provider = database.Dialect.ProviderName;

    private readonly ILogger _log = logger ?? NullLogger<LocalFilterHitMaterializer>.Instance;

    public async Task MaterializeAsync(
        string projectId,
        IReadOnlyList<MaterializableScenario> scenarios,
        FilterConditionContext context,
        CancellationToken cancellationToken,
        bool replaceAll = true)
    {
        await database.EnsureReadyAsync(projectId, cancellationToken);
        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        if (replaceAll)
        {
            foreach (var statement in FilterHitInsertSql.DeleteAll(string.Empty))
            {
                await using var clear = connection.CreateCommand();
                clear.Transaction = transaction;
                clear.CommandText = statement;
                await clear.ExecuteNonQueryLoggedAsync(_log, _provider, cancellationToken);
            }
        }

        foreach (var saved in scenarios)
        {
            if (!replaceAll)
            {
                foreach (var statement in FilterHitInsertSql.DeleteOne(string.Empty))
                {
                    await using var clear = connection.CreateCommand();
                    clear.Transaction = transaction;
                    clear.CommandText = statement;
                    clear.AddWithValue("@scenarioId", saved.ScenarioId);
                    await clear.ExecuteNonQueryLoggedAsync(_log, _provider, cancellationToken);
                }
            }

            await FilterHitInsertSql.InsertOneAsync(
                sql =>
                {
                    var command = connection.CreateCommand();
                    command.CommandText = sql;
                    return command;
                },
                transaction,
                database.Dialect,
                tablePrefix: string.Empty,
                schemaPrefix: string.Empty,
                saved.ScenarioId,
                saved.Spec,
                context,
                _log,
                _provider,
                cancellationToken);
        }

        if (replaceAll)
        {
            await ResultStaleStateSql.ClearFilterWithinAsync(
                connection, transaction, cancellationToken, schemaPrefix: string.Empty);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(CancellationToken.None);
    }
}
