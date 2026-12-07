using JET.AuditCore;
using Xunit;

namespace JET.Tests.AuditCore;

/// <summary>
/// 中央三層表名登錄（<see cref="JetSchemaCatalog"/>）的結構不變量與逐表對照測試。
/// 這是純 AuditCore 單元測試，不碰 I/O。它檢查實體名與審計用名稱都不重複，逐表核對審計用名稱、層級與曝光設定，
/// 也確認每筆都有已定義的層級與曝光值，DataView 與 StructureOnly 的表都有非空的審計用名稱。
/// 實體表是否有漏登錄，另外由 Infrastructure 層針對真實 SQLite 的測試把關。
/// </summary>
public sealed class JetSchemaCatalogTests
{
    /// <summary>實體表名是查表的鍵，逐字元比對（區分大小寫）時不得重複。</summary>
    [Fact]
    public void All_PhysicalNames_AreUnique()
    {
        var names = JetSchemaCatalog.All.Select(e => e.PhysicalName).ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>審計用名稱是對外身分，逐字元比對（區分大小寫）時不得重複，兩張實體表不得對應到同一個審計用名稱。</summary>
    [Fact]
    public void All_CanonicalNames_AreUnique()
    {
        var names = JetSchemaCatalog.All.Select(e => e.CanonicalName).ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>每筆的 layer 與 audience 都必須是列舉裡有定義的值，不能是轉型得來、沒有對應成員的數值。</summary>
    [Fact]
    public void All_Entries_HaveDefinedLayerAndAudience()
    {
        Assert.All(JetSchemaCatalog.All, e =>
        {
            Assert.True(Enum.IsDefined(e.Layer), $"{e.PhysicalName} 的 Layer 非法。");
            Assert.True(Enum.IsDefined(e.Audience), $"{e.PhysicalName} 的 Audience 非法。");
        });
    }

    /// <summary>每筆都必須有非空白的實體名、審計用名稱與說明，目錄裡不能有只填一半的條目。</summary>
    [Fact]
    public void All_Entries_HaveNonEmptyNamesAndDescription()
    {
        Assert.All(JetSchemaCatalog.All, e =>
        {
            Assert.False(string.IsNullOrWhiteSpace(e.PhysicalName));
            Assert.False(string.IsNullOrWhiteSpace(e.CanonicalName), $"{e.PhysicalName} 的審計用名稱為空。");
            Assert.False(string.IsNullOrWhiteSpace(e.Description), $"{e.PhysicalName} 的說明為空。");
        });
    }

    /// <summary>
    /// 會在資料預覽或結構總覽顯示的表（DataView 與 StructureOnly）必須有非空的審計用名稱，
    /// 結構總覽會拿這個名稱來顯示，不得為空字串。
    /// </summary>
    [Fact]
    public void ExposedEntries_HaveNonEmptyCanonicalName()
    {
        var exposed = JetSchemaCatalog.All
            .Where(e => e.Audience is SchemaAudience.DataView or SchemaAudience.StructureOnly);

        Assert.All(exposed, e =>
            Assert.False(string.IsNullOrWhiteSpace(e.CanonicalName),
                $"曝光表「{e.PhysicalName}」缺審計用名稱。"));
    }

    /// <summary>恰好 7 張 DataView 表，多一張或少一張都會失敗。</summary>
    [Fact]
    public void DataView_HasExactlySevenTables()
    {
        Assert.Equal(7, JetSchemaCatalog.ByAudience(SchemaAudience.DataView).Count());
    }

    /// <summary>鎖定 DataView 集合的實體表名：結構總覽標記為可瀏覽的就是這七張表。</summary>
    [Fact]
    public void DataView_PhysicalNames_AreLocked()
    {
        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            "pbc_gl",
            "pbc_tb",
            "gl",
            "tb",
            "account_mapping",
            "authorized_preparer",
            "calendar_day"
        };

        var actual = JetSchemaCatalog
            .ByAudience(SchemaAudience.DataView)
            .Select(e => e.PhysicalName)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// 逐表對照實體表名對應的審計用名稱、層級與曝光設定。
    /// 涵蓋全部 30 張登錄表，只要審計用名稱、層級或曝光設定任一項異動就會失敗。
    /// </summary>
    [Theory]
    // Source / DataView
    [InlineData("pbc_gl", "PBC-GL", SchemaLayer.Source, SchemaAudience.DataView)]
    [InlineData("pbc_tb", "PBC-TB", SchemaLayer.Source, SchemaAudience.DataView)]
    [InlineData("account_mapping", "ACCOUNT_MAPPING", SchemaLayer.Source, SchemaAudience.DataView)]
    [InlineData("authorized_preparer", "AUTHORIZED_PREPARER", SchemaLayer.Source, SchemaAudience.DataView)]
    [InlineData("calendar_day", "DATE_DIMENSION", SchemaLayer.Source, SchemaAudience.DataView)]
    // Staging / DataView
    [InlineData("gl", "GL、GL(未納入測試)", SchemaLayer.Staging, SchemaAudience.DataView)]
    [InlineData("tb", "TB", SchemaLayer.Staging, SchemaAudience.DataView)]
    // Target / StructureOnly
    [InlineData("validation_result", "VALIDATION_OVERVIEW", SchemaLayer.Target, SchemaAudience.StructureOnly)]
    [InlineData("prescreen_result", "PRESCREEN_RESULT", SchemaLayer.Target, SchemaAudience.StructureOnly)]
    [InlineData("filter_hit", "FILTER_HITS", SchemaLayer.Target, SchemaAudience.StructureOnly)]
    // 儲存情境時一併存下每筆分錄符合第幾組第幾條，只給傳票分錄的說明讀，不在結構總覽列出。
    [InlineData("filter_hit_condition", "FILTER_HIT_CONDITIONS", SchemaLayer.Target, SchemaAudience.Hidden)]
    [InlineData("inf_sample", "INF_SAMPLE", SchemaLayer.Target, SchemaAudience.StructureOnly)]
    // System / StructureOnly 與 Hidden
    [InlineData("field_mapping", "FIELD_MAPPING_INFO", SchemaLayer.System, SchemaAudience.StructureOnly)]
    [InlineData("field_mapping_previous", "FIELD_MAPPING_PREVIOUS", SchemaLayer.System, SchemaAudience.Hidden)]
    [InlineData("account_category", "ACCOUNT_CATEGORY", SchemaLayer.System, SchemaAudience.StructureOnly)]
    [InlineData("account_category_path", "ACCOUNT_CATEGORY_PATH", SchemaLayer.System, SchemaAudience.Hidden)]
    [InlineData("filter_scenario", "FILTER_CRITERIA", SchemaLayer.System, SchemaAudience.StructureOnly)]
    [InlineData("import_batch", "IMPORT_BATCH", SchemaLayer.System, SchemaAudience.StructureOnly)]
    [InlineData("import_batch_source", "IMPORT_BATCH_SOURCE", SchemaLayer.System, SchemaAudience.StructureOnly)]
    // System / Hidden
    [InlineData("field_info", "FIELD_INFO", SchemaLayer.System, SchemaAudience.Hidden)]
    [InlineData("gl_rde_field", "GL_RDE_FIELD", SchemaLayer.System, SchemaAudience.Hidden)]
    [InlineData("gl_control_total", "GL_CONTROL_TOTAL", SchemaLayer.System, SchemaAudience.Hidden)]
    [InlineData("result_stale_state", "RESULT_STALE_STATE", SchemaLayer.System, SchemaAudience.Hidden)]
    [InlineData("project_setting", "PROJECT_SETTING", SchemaLayer.System, SchemaAudience.Hidden)]
    [InlineData("message_log", "MESSAGE_LOG", SchemaLayer.System, SchemaAudience.Hidden)]
    [InlineData("operation_log", "OPERATION_LOG", SchemaLayer.System, SchemaAudience.Hidden)]
    [InlineData("schema_info", "SCHEMA_INFO", SchemaLayer.System, SchemaAudience.Hidden)]
    // Staging / Hidden (ETL scratch)
    [InlineData("pbc_account_mapping", "ACCOUNT_MAPPING_PBC", SchemaLayer.Staging, SchemaAudience.Hidden)]
    [InlineData("pbc_authorized_preparer", "AUTHORIZED_PREPARER_PBC", SchemaLayer.Staging, SchemaAudience.Hidden)]
    [InlineData("gl_rde_value", "GL_RDE_VALUE", SchemaLayer.Staging, SchemaAudience.Hidden)]
    public void Entry_Physical_MapsTo_CanonicalLayerAudience(
        string physical, string expectedCanonical, object expectedLayer, object expectedAudience)
    {
        Assert.True(JetSchemaCatalog.TryGet(physical, out var entry),
            $"登錄表缺少實體表「{physical}」。");
        Assert.Equal(expectedCanonical, entry.CanonicalName);
        Assert.Equal(Assert.IsType<SchemaLayer>(expectedLayer), entry.Layer);
        Assert.Equal(Assert.IsType<SchemaAudience>(expectedAudience), entry.Audience);
    }

    /// <summary>對照清單的列數必須等於目錄總數，確保逐表對照沒有漏列任何登錄條目。</summary>
    [Fact]
    public void DecisionTable_Covers_EveryEntry()
    {
        // 上面 [Theory] 列舉的實體表名集合必須與 All 完全相同，確保雙向涵蓋。
        var decisionTablePhysicals = new HashSet<string>(StringComparer.Ordinal)
        {
            "pbc_gl", "pbc_tb", "account_mapping",
            "authorized_preparer", "calendar_day", "gl",
            "tb", "validation_result", "prescreen_result", "filter_hit", "filter_hit_condition",
            "inf_sample", "field_mapping", "field_mapping_previous",
            "account_category", "account_category_path",
            "filter_scenario", "gl_rde_field", "result_stale_state", "project_setting",
            "import_batch", "import_batch_source", "field_info", "gl_control_total", "message_log",
            "operation_log",
            "schema_info", "pbc_account_mapping", "pbc_authorized_preparer",
            "gl_rde_value"
        };

        var catalogPhysicals = JetSchemaCatalog.All
            .Select(e => e.PhysicalName)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(catalogPhysicals, decisionTablePhysicals);
    }

    /// <summary>ResolveCanonical 對已登錄的表名回傳審計用名稱，對未登錄的表名回傳 null，不會自己產生替代名稱。</summary>
    [Fact]
    public void ResolveCanonical_KnownAndUnknown()
    {
        // 用全系統統一的資料名稱。
        Assert.Equal("GL、GL(未納入測試)", JetSchemaCatalog.ResolveCanonical("gl"));
        Assert.Null(JetSchemaCatalog.ResolveCanonical("no_such_table"));
    }

    /// <summary>審計用名稱不得包含 V、R、A 後面接數字的流水代號，應維持可讀的業務詞彙。</summary>
    [Fact]
    public void All_CanonicalNames_AreCodeFree()
    {
        Assert.All(JetSchemaCatalog.All, e =>
            Assert.DoesNotMatch("[VRA][0-9]", e.CanonicalName));
    }
}
