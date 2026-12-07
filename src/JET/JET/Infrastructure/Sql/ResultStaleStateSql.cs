using System.Data.Common;
using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// 更新 <c>result_stale_state</c> 的過期標記。這張表只有一列，記驗證、預篩選與篩選的結果是否過期。
/// 每個方法都在呼叫端的交易裡執行，標記和結果的清除或寫入同時生效。
/// schemaPrefix 由呼叫端傳入，SQLite 固定是空字串。
/// </summary>
internal static class ResultStaleStateSql
{
    internal static async Task MarkInvalidatedWithinAsync(
        DbConnection connection,
        DbTransaction transaction,
        AuditDependencyImpact impact,
        CancellationToken cancellationToken,
        string schemaPrefix)
    {
        var statements = new List<string>(3);

        if (impact.InvalidateValidation)
        {
            statements.Add(
                $"""
                UPDATE {schemaPrefix}result_stale_state
                SET validation_stale = 1
                WHERE singleton = 1
                  AND (
                      EXISTS (
                          SELECT 1
                          FROM {schemaPrefix}validation_result));
                """);
        }

        if (impact.InvalidatePrescreen)
        {
            statements.Add(
                $"""
                UPDATE {schemaPrefix}result_stale_state
                SET prescreen_stale = 1
                WHERE singleton = 1
                  AND EXISTS (
                      SELECT 1
                      FROM {schemaPrefix}prescreen_result);
                """);
        }

        if (impact.InvalidateFilterScenarioDefinitions)
        {
            // 同一交易會刪掉全部情境與命中，沒有可重跑的篩選，所以標記回到「從未執行」，與 filter.commit 空清單一致。
            statements.Add($"UPDATE {schemaPrefix}result_stale_state SET filter_stale = 0 WHERE singleton = 1;");
        }
        else if (impact.InvalidateFilterHits)
        {
            statements.Add(FilterInvalidationStatement(schemaPrefix));
        }

        await ExecuteWithinAsync(
            connection,
            transaction,
            statements,
            cancellationToken);
    }

    internal static Task ClearResultWithinAsync(
        DbConnection connection,
        DbTransaction transaction,
        ResultKind kind,
        CancellationToken cancellationToken,
        string schemaPrefix) =>
        kind switch
        {
            ResultKind.Validation => ClearWithinAsync(
                connection,
                transaction,
                "validation_stale",
                cancellationToken,
                schemaPrefix),
            ResultKind.Prescreen => ClearWithinAsync(
                connection,
                transaction,
                "prescreen_stale",
                cancellationToken,
                schemaPrefix),
            _ => Task.CompletedTask
        };

    internal static Task ClearFilterWithinAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken,
        string schemaPrefix) =>
        ClearWithinAsync(
            connection,
            transaction,
            "filter_stale",
            cancellationToken,
            schemaPrefix);

    internal static Task MarkFilterInvalidatedWithinAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken,
        string schemaPrefix) =>
        ExecuteWithinAsync(
            connection,
            transaction,
            [FilterInvalidationStatement(schemaPrefix)],
            cancellationToken);

    private static string FilterInvalidationStatement(string schemaPrefix) =>
        $"""
        UPDATE {schemaPrefix}result_stale_state
        SET filter_stale = 1
        WHERE singleton = 1
          AND (
              EXISTS (
                  SELECT 1
                  FROM {schemaPrefix}filter_hit)
              OR EXISTS (
                  SELECT 1
                  FROM {schemaPrefix}filter_scenario));
        """;

    private static Task ClearWithinAsync(
        DbConnection connection,
        DbTransaction transaction,
        string column,
        CancellationToken cancellationToken,
        string schemaPrefix) =>
        ExecuteWithinAsync(
            connection,
            transaction,
            [$"UPDATE {schemaPrefix}result_stale_state SET {column} = 0 WHERE singleton = 1;"],
            cancellationToken);

    private static async Task ExecuteWithinAsync(
        DbConnection connection,
        DbTransaction transaction,
        IReadOnlyList<string> statements,
        CancellationToken cancellationToken)
    {
        if (statements.Count == 0)
        {
            return;
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = string.Join(Environment.NewLine, statements);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
