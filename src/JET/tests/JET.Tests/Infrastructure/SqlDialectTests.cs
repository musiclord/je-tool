using JET.Infrastructure;
using JET.AuditCore;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// ISqlDialect 的 provider 差異片段契約：參數命名、週末判定、不分大小寫包含與限制列數子句。
/// </summary>
public sealed class SqlDialectTests
{
    [Theory]
    [InlineData(0, "@p0")]
    [InlineData(7, "@p7")]
    public void ParameterName_SqliteIndex_ReturnsAtPrefixedOrdinal(int index, string expected)
    {
        ISqlDialect dialect = SqliteDialect.Instance;

        var actual = dialect.ParameterName(index);

        Assert.Equal(expected, actual);
    }

    // 週末述詞：非工作日用 .NET DayOfWeek 的編碼，週日是 0，週六是 6。預設 {0, 6} 時，週六與週日算週末。
    [Fact]
    public void WeekendPredicate_SqliteDefaultSatSun_ReturnsStrftimeInZeroSix()
    {
        ISqlDialect dialect = SqliteDialect.Instance;

        var actual = dialect.WeekendPredicate("gl.posting_date", new[] { 0, 6 });

        Assert.Equal("strftime('%w', gl.posting_date) IN ('0','6')", actual);
    }

    // 中東式週五與週六放假：標準值 {5, 6} 對應相同的 strftime 星期碼。
    [Fact]
    public void WeekendPredicate_SqliteFridaySaturday_ReturnsStrftimeInFiveSix()
    {
        ISqlDialect dialect = SqliteDialect.Instance;

        var actual = dialect.WeekendPredicate("gl.posting_date", new[] { 5, 6 });

        Assert.Equal("strftime('%w', gl.posting_date) IN ('5','6')", actual);
    }

    // 邊界情況：空集合產生恆偽條件，週末規則不會命中任何資料。
    [Fact]
    public void WeekendPredicate_SqliteEmpty_ReturnsAlwaysFalse()
    {
        ISqlDialect dialect = SqliteDialect.Instance;

        var actual = dialect.WeekendPredicate("gl.posting_date", System.Array.Empty<int>());

        Assert.Equal("0 = 1", actual);
    }

    [Fact]
    public void ContainsIgnoreCase_SqliteColumnExpression_ReturnsUpperCoalesceInstrPredicate()
    {
        ISqlDialect dialect = SqliteDialect.Instance;

        var actual = dialect.ContainsIgnoreCase("gl.description", "@p2");

        Assert.Equal("instr(UPPER(COALESCE(gl.description, '')), @p2) > 0", actual);
    }

    [Fact]
    public void LimitClause_SqliteParameterName_ReturnsLimitClause()
    {
        ISqlDialect dialect = SqliteDialect.Instance;

        var actual = dialect.LimitClause("@limit");

        Assert.Equal("LIMIT @limit", actual);
    }
}
