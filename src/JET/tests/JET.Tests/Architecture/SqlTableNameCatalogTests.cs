using System.Text.RegularExpressions;
using JET.AuditCore;
using JET.Domain;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 案件資料庫的表名以 <c>JetSchemaCatalog</c> 的登錄為準。SQL 裡直接寫表名，方便閱讀，也讓其他讀 SQL 文字的檢查認得出來。
/// 這裡掃描產品原始碼的每個字串，核對 FROM、JOIN、INTO 這類關鍵字後面的名稱都登錄過，打錯或漏改時指出檔案與行號。
/// 表名單獨當成值傳遞時前面沒有關鍵字，掃描認不出來，所以要用登錄表的常數。
/// 有兩種錯誤這裡查不出來。把一張登錄過的表寫成另一張登錄過的表時，要靠固定答案的測試。
/// 用逗號連接的第二張表也掃描不到，例如 <c>FROM gl g, tb t</c>，所以資料表之間要用 JOIN 連接。
/// 產品裡只有 ProjectSchema 查欄位清單的那一句用逗號，連接的是 SQLite 內建的函式。
/// </summary>
public sealed partial class SqlTableNameCatalogTests
{
    /// <summary>不在登錄表的合法名稱：SQLite 內建的表與函式，以及 UPDATE 後面不是表名的關鍵字。</summary>
    private static readonly HashSet<string> BuiltInNames =
        new(["sqlite_master", "sqlite_temp_master", "json_each", "SET", "OF"], StringComparer.Ordinal);

    /// <summary>關鍵字後面的表名由變數決定的地方：檔案、大括號裡的內容、表名從哪裡來。</summary>
    private sealed record VariableTable(string File, string Expression, string Source);

    private static readonly VariableTable[] VariableTables =
    [
        new("AuditCore/HitVoucherRows.cs", "{evaluatedSource}", "呼叫端在同一句 SQL 定義的 WITH 查詢 evaluated。"),
        new("Infrastructure/FileIO/AccessTableReader.cs", "[", "使用者選的 Access 來源檔裡的表，不是案件資料庫。"),
        new("Infrastructure/Persistence/AccountMappingDifferenceQuery.cs", "{table}", "同一句 SQL 的兩個 WITH 查詢擇一。"),
        new("Infrastructure/Persistence/Local/LocalDataPreviewRepository.cs", "{stagingTable}", "登錄表的常數。"),
        new("Infrastructure/Persistence/Local/LocalDevDatabaseInspector.cs", "{QuoteIdentifier(name)}", "從案件資料庫查出的表名。"),
        new("Infrastructure/Persistence/Local/LocalDevDatabaseInspector.cs", "{QuoteIdentifier(tableName)}", "先核對過存在於案件資料庫的表名。"),
        new("Infrastructure/Persistence/Local/LocalImportRepository.cs", "{stagingTable}", "StagingTableFor 回傳登錄表的常數。"),
        new("Infrastructure/Persistence/Local/LocalImportRepository.cs", "{targetTable}", "TargetTableFor 回傳登錄表的常數。"),
        new("Infrastructure/Persistence/Local/LocalMappingStateStore.cs", "{table}", "登錄表的常數。"),
        new("Infrastructure/Persistence/Local/LocalMappingValueProfileRepository.cs",
            "{(fillDownProfile ? \"filled\" : \"profile_values\")}", "同一句 SQL 的兩個 WITH 查詢擇一。"),
        new("Infrastructure/Persistence/Local/LocalResultStore.cs", "{ResultTables.For(record.Kind)}", "ResultTables 回傳登錄表的常數。"),
        new("Infrastructure/Persistence/Local/LocalResultStore.cs", "{ResultTables.For(kind)}", "ResultTables 回傳登錄表的常數。"),
        new("Infrastructure/Persistence/Local/SqliteBulkRowWriter.cs", "{table}", "呼叫端傳入登錄表的常數。"),
        new("Infrastructure/Persistence/MappingValueProfileNormalization.cs", "{source}", "呼叫端在同一句 SQL 定義的 WITH 查詢。"),
        new("Infrastructure/ProcessingLog/ProcessingLogEntries.cs", "[", "案件記錄裡給人看的查詢文字，用畫面上的名稱，不送進資料庫。"),
        new("Infrastructure/Sql/WorkingPaperHighRiskVoucherDetailPreparedSession.cs", "{_voucherTable}", "匯出時自己建立的暫存表。"),
        new("Infrastructure/Sql/WorkingPaperHighRiskVoucherDetailPreparedSession.cs", "{_tagTable}", "匯出時自己建立的暫存表。"),
    ];

    [Fact]
    public void ProductionSql_NamesOnlyTablesInTheSchemaCatalog()
    {
        var literals = ProductionLiterals().ToArray();
        var known = JetSchemaCatalog.All.Select(entry => entry.PhysicalName)
            .Concat(literals.SelectMany(literal => LocalNames(literal.Text)))
            .Concat(BuiltInNames)
            .ToHashSet(StringComparer.Ordinal);
        var references = literals
            .SelectMany(literal => TableReferences(literal.Text)
                .Where(reference => reference.Name.Length > 0)
                .Select(reference => (literal.File, Line: literal.Line + reference.LineOffset, reference.Name)))
            .ToArray();

        var unknown = references
            .Where(reference => !known.Contains(reference.Name) && !IsWordInMessage(reference.File, reference.Name))
            .Select(reference => $"{reference.File}:{reference.Line}: {reference.Name}")
            .ToArray();
        Assert.True(
            unknown.Length == 0,
            "下列 SQL 用到沒有登錄的表名。名稱打錯就改正，新增的資料表要登錄在 JetSchemaCatalog：\n  "
                + string.Join("\n  ", unknown));

        // 每張登錄的表都要被掃到，確認掃描規則有效，也確認登錄表沒有留下已經不用的表。
        Assert.Empty(JetSchemaCatalog.All.Select(entry => entry.PhysicalName)
            .Except(references.Select(reference => reference.Name)));
    }

    [Fact]
    public void ProductionSql_TakesTableNamesFromVariablesOnlyWhereListed()
    {
        var found = ProductionLiterals()
            .SelectMany(literal => TableReferences(literal.Text)
                .Where(reference => reference.Name.Length == 0)
                .Select(reference => (literal.File, Line: literal.Line + reference.LineOffset, reference.Expression)))
            .ToArray();

        var unlisted = found
            .Where(item => !VariableTables.Any(entry => entry.File == item.File && entry.Expression == item.Expression))
            .Select(item => $"{item.File}:{item.Line}: {item.Expression}")
            .ToArray();
        Assert.True(
            unlisted.Length == 0,
            "下列 SQL 的表名由變數決定，掃描無法核對。請直接寫表名，或在 VariableTables 寫明表名從哪裡來：\n  "
                + string.Join("\n  ", unlisted));
        Assert.Empty(VariableTables
            .Where(entry => !found.Any(item => item.File == entry.File && item.Expression == entry.Expression))
            .Select(entry => $"清單過期，找不到對應的 SQL：{entry.File} 的 {entry.Expression}"));
    }

    /// <summary>
    /// 整個字串剛好是表名時，代表表名被當成值使用，要改用登錄表的常數。
    /// 資料集種類的值 gl、tb 與 account_mapping 和表名同字，從字串分不出是哪一種，所以不列入。
    /// </summary>
    [Fact]
    public void ProductionCode_UsesCatalogConstantsWhenATableNameIsAValue()
    {
        var names = JetSchemaCatalog.All.Select(entry => entry.PhysicalName)
            .Except(Enum.GetValues<DatasetKind>().Select(DatasetKindNames.ToStorageName))
            .ToHashSet(StringComparer.Ordinal);

        var values = ProductionLiterals()
            .Where(literal => literal.File != "AuditCore/JetSchemaCatalog.cs" && names.Contains(literal.Text))
            .Select(literal => $"{literal.File}:{literal.Line}: \"{literal.Text}\"")
            .ToArray();

        Assert.True(
            values.Length == 0,
            "下列程式把表名寫成字串值，請改用 JetSchemaCatalog 的常數：\n  " + string.Join("\n  ", values));
    }

    [Theory]
    [InlineData("SELECT 1 FROM gll g", "gll")]
    [InlineData("SELECT 1 FROM {schemaPrefix}acount_mapping m", "acount_mapping")]
    [InlineData("LEFT JOIN {{schemaPrefix}}tbb ON 1 = 1", "tbb")]
    [InlineData("INSERT INTO filter_hits (entry_id)", "filter_hits")]
    [InlineData("INSERT INTO gll(entry_id)", "gll")]
    [InlineData("entry_id INTEGER REFERENCES gll(entry_id)", "gll")]
    [InlineData("SELECT 1\\nFROM gll", "gll")]
    [InlineData("UPDATE schema_inf SET value = 1", "schema_inf")]
    [InlineData("CREATE TABLE IF NOT EXISTS new_table (id INTEGER)", "new_table")]
    [InlineData("CREATE INDEX IF NOT EXISTS ix_a ON new_table (id)", "new_table")]
    [InlineData("CREATE TRIGGER t BEFORE DELETE ON old_log BEGIN", "old_log")]
    [InlineData("SELECT 1\nFROM {p}\n    {table}", "")]
    [InlineData("DELETE FROM {table};", "")]
    [InlineData("SELECT COUNT(*) FROM ", "")]
    [InlineData("SELECT * FROM [{name}]", "")]
    [InlineData("SELECT name FROM main.sqlite_master", "sqlite_master")]
    public void TableReferences_FindsTheNameAfterEachKeyword(string sql, string expected)
    {
        Assert.Contains(TableReferences(sql), reference => reference.Name == expected);
    }

    [Theory]
    [InlineData("SELECT 1 FROM (SELECT 2)")]
    [InlineData("SELECT 1 FROM\n    (SELECT 2)")]
    [InlineData("這份檔案 from 是英文單字，不是 SQL")]
    [InlineData("ORDER BY g.entry_id")]
    public void TableReferences_IgnoresTextThatNamesNoTable(string text)
    {
        Assert.Empty(TableReferences(text));
    }

    [Theory]
    [InlineData("INSERT INTO {table}({columns})", "{table}")]
    [InlineData("SELECT 1 FROM {ResultTables.For(kind)} r", "{ResultTables.For(kind)}")]
    [InlineData("SELECT 1\nFROM {{source}}", "{{source}}")]
    public void TableReferences_KeepsTheExpressionThatNamesTheTable(string sql, string expected)
    {
        var reference = Assert.Single(TableReferences(sql));
        Assert.Equal("", reference.Name);
        Assert.Equal(expected, reference.Expression);
    }

    /// <summary>結構檢查的錯誤訊息裡有英文「ALTER TABLE statement」，後面那個字不是表名。</summary>
    private static bool IsWordInMessage(string file, string name) =>
        file == "Infrastructure/Persistence/Sqlite/ProjectSchema.cs" && name == "statement";

    private sealed record TableReference(string Name, string Expression, int LineOffset);

    /// <summary>關鍵字後面的表名。前面可以有代表 schema 的大括號。只有大括號或字串在關鍵字後結束時，名稱是空字串。</summary>
    private static IEnumerable<TableReference> TableReferences(string sql) =>
        TableKeyword().Matches(sql).Select(match => new TableReference(
            match.Groups["name"].Value,
            match.Groups["hole"].Value,
            CSharpSourceText.CountNewLines(sql, match.Groups["name"].Index)));

    /// <summary>同一份程式自己定義的名稱：WITH 查詢的名稱，以及用過就丟的暫存表。</summary>
    private static IEnumerable<string> LocalNames(string sql) =>
        CommonTableExpression().Matches(sql).Concat(TemporaryTable().Matches(sql))
            .Select(match => match.Groups["name"].Value);

    private static IEnumerable<(string File, int Line, string Text)> ProductionLiterals() =>
        from file in ProductSources.CSharpFiles()
        let source = ProductSources.Product(file)
        from literal in CSharpSourceText.StringLiterals(source)
        select (file, 1 + CSharpSourceText.CountNewLines(source, literal.Offset), literal.Text);

    [GeneratedRegex("""
        (?:\b|(?<=\\[nrt]))(?:FROM|JOIN|INTO|UPDATE|REFERENCES
            |(?:CREATE|DROP|ALTER)\s+(?:TEMP\s+|TEMPORARY\s+)?TABLE(?:\s+IF\s+(?:NOT\s+)?EXISTS)?
            |INDEX\s+(?:IF\s+NOT\s+EXISTS\s+)?[\w{}]+\s+ON
            |(?:BEFORE|AFTER)\s+(?:INSERT|DELETE|UPDATE)(?:\s+OF\s+[\w,\s]+?)?\s+ON)
        (?>\s+)(?:(?<hole>\[)|(?:main\.)?(?<hole>\{\{?[^{}]*\}\}?)?\.?(?:(?<name>[A-Za-z_]\w*)(?!\w)|(?(hole)(?!\w)|(?![\w({]))))
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex TableKeyword();

    [GeneratedRegex(@"\b(?<name>[a-z_]\w*)\s*(?:\([\w,\s]*\)\s*)?AS\s+(?:NOT\s+)?(?:MATERIALIZED\s+)?\(", RegexOptions.CultureInvariant)]
    private static partial Regex CommonTableExpression();

    [GeneratedRegex(@"\bCREATE\s+TEMP(?:ORARY)?\s+TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?(?<name>[a-z_]\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex TemporaryTable();
}
