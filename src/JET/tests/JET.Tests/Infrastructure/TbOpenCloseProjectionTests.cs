using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// TB 金額模式 OpenClose 與 OpenCloseBySide 寫進 tb 的測試，兩種模式的換算照舊版。
/// 投影純函式由 <see cref="TbRowProjector"/> 負責，這裡驗證換算後的值確實寫進 tb。
/// 預期值依規格手算：OpenClose 是 closing−opening，OpenCloseBySide 是 (cdr−ccr)−(odr−ocr)，再乘上 scale=10000。
/// 斷言同時核對科目編號與金額。
/// </summary>
public sealed class TbOpenCloseProjectionTests
{
    private const int Scale = 10_000;

    private static async IAsyncEnumerable<StagingRow> ToAsync(IEnumerable<StagingRow> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
        }

        await Task.CompletedTask;
    }

    private static ImportSourceDescriptor Source() => new(@"C:\tb.xlsx", "tb.xlsx", null, null, null);

    private static async Task<long> ScalarAsync(ILocalProjectDatabase db, string projectId, string sql)
    {
        await using var connection = db.CreateConnection(projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync();
        return result is DBNull or null ? 0L : Convert.ToInt64(result);
    }

    private static ILocalProjectDatabase MakeDatabase(string provider, JetProjectFolder folder) =>
        new SqliteProjectDatabase(folder);

    // OpenClose：期末 − 期初。兩科目一正一負變動。
    [Theory]
    [InlineData("sqlite")]
    public async Task OpenClose_ProjectsClosingMinusOpening(string provider)
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = MakeDatabase(provider, folder);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 案件資料庫只在建立案件時產生，讀寫前的檢查不順便建表，所以照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        var rows = new List<StagingRow>
        {
            new(2, new Dictionary<string, string>
            {
                ["acc"] = "1101", ["name"] = "現金", ["opening"] = "1000", ["closing"] = "1500"
            }),
            new(3, new Dictionary<string, string>
            {
                ["acc"] = "1102", ["name"] = "銀行", ["opening"] = "800", ["closing"] = "300"
            })
        };

        var batch = (await new LocalImportRepository(db).ReplaceBatchAsync(
            projectId, DatasetKind.Tb, [new ImportSourceInput(Source(),
            ["acc", "name", "opening", "closing"], ToAsync(rows))], CancellationToken.None)).Batch;

        var spec = new TbMappingSpec(
            new Dictionary<string, string>
            {
                [TbMappingKeys.AccountNumber] = "acc",
                [TbMappingKeys.AccountName] = "name",
                [TbMappingKeys.OpeningBalance] = "opening",
                [TbMappingKeys.ClosingBalance] = "closing"
            },
            TbChangeMode.OpenClose);

        var result = await new LocalTbRepository(db).ProjectStagingToTargetAsync(
            projectId, batch.BatchId, spec, Scale, committedUtc: DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.ProjectedRowCount);
        Assert.Equal(5_000_000L, await ScalarAsync(db, projectId,
            "SELECT change_amount_scaled FROM tb WHERE account_number='1101'"));
        Assert.Equal(-5_000_000L, await ScalarAsync(db, projectId,
            "SELECT change_amount_scaled FROM tb WHERE account_number='1102'"));
    }

    // OpenCloseBySide：(期末借 − 期末貸) − (期初借 − 期初貸)。借方科目與貸方科目各 +500。
    [Theory]
    [InlineData("sqlite")]
    public async Task OpenCloseBySide_ProjectsNetSideChange(string provider)
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = MakeDatabase(provider, folder);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        var rows = new List<StagingRow>
        {
            new(2, new Dictionary<string, string>
            {
                ["acc"] = "1101", ["name"] = "現金",
                ["odr"] = "1000", ["ocr"] = "0", ["cdr"] = "1500", ["ccr"] = "0"
            }),
            new(3, new Dictionary<string, string>
            {
                ["acc"] = "2101", ["name"] = "應付帳款",
                ["odr"] = "0", ["ocr"] = "800", ["cdr"] = "0", ["ccr"] = "300"
            })
        };

        var batch = (await new LocalImportRepository(db).ReplaceBatchAsync(
            projectId, DatasetKind.Tb, [new ImportSourceInput(Source(),
            ["acc", "name", "odr", "ocr", "cdr", "ccr"], ToAsync(rows))], CancellationToken.None)).Batch;

        var spec = new TbMappingSpec(
            new Dictionary<string, string>
            {
                [TbMappingKeys.AccountNumber] = "acc",
                [TbMappingKeys.AccountName] = "name",
                [TbMappingKeys.OpeningDebitBalance] = "odr",
                [TbMappingKeys.OpeningCreditBalance] = "ocr",
                [TbMappingKeys.ClosingDebitBalance] = "cdr",
                [TbMappingKeys.ClosingCreditBalance] = "ccr"
            },
            TbChangeMode.OpenCloseBySide);

        var result = await new LocalTbRepository(db).ProjectStagingToTargetAsync(
            projectId, batch.BatchId, spec, Scale, committedUtc: DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.ProjectedRowCount);
        Assert.Equal(5_000_000L, await ScalarAsync(db, projectId,
            "SELECT change_amount_scaled FROM tb WHERE account_number='1101'"));
        Assert.Equal(5_000_000L, await ScalarAsync(db, projectId,
            "SELECT change_amount_scaled FROM tb WHERE account_number='2101'"));
    }
}
