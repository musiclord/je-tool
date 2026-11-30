using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using JET.Application;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;
using static JET.Tests.Application.ResultInvalidationTestSupport;

namespace JET.Tests.Application;

/// <summary>結果失效矩陣：用 SQLite 提供者核對九種上游改寫各會讓哪些結果失效。</summary>
public sealed class ResultInvalidationMatrixSqliteTests
{
    public static IEnumerable<object[]> SqliteMatrixCases() => LocalMatrixCases("sqlite");

    [Theory]
    [MemberData(nameof(SqliteMatrixCases))]
    public Task MutationActionCaller_LocalProviders_PreserveExactInvalidationMatrixAndExceptions(
        string databaseProvider,
        MatrixMutation mutation,
        bool clearsValidation,
        bool clearsPrescreen,
        bool clearsFilterHits) =>
        RunInvalidationMatrixAsync(
            databaseProvider,
            mutation,
            clearsValidation,
            clearsPrescreen,
            clearsFilterHits);
}
