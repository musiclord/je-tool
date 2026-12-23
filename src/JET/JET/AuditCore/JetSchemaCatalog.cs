namespace JET.AuditCore;

/// <summary>
/// 資料表在資料流裡屬於哪一層：來源（Source）、標準化暫存（Staging）、可報導的結果（Target），
/// 另外加上只放系統表的 System 層。
///
/// 前三層是資料從匯入、經過標準化、到成為可報導結果的三個階段，無法直接從實體表名推斷。
/// 實體表名不帶分層字首，直接取畫面的名稱或舊版對這份資料的稱呼，
/// 例如 <c>account_mapping</c> 與 <c>calendar_day</c> 都屬於 Source，分別是匯入的科目對照與假日曆。
/// 所以資料表屬於哪一層，一律看登錄裡寫的層。
/// </summary>
internal enum SchemaLayer
{
    /// <summary>來源層：匯入的資料，例如 PBC-GL、PBC-TB、ACCOUNT_MAPPING。</summary>
    Source,

    /// <summary>暫存層（ETL）：標準化後的 GL 與 TB。</summary>
    Staging,

    /// <summary>報表層：可以判讀、報導的測試結果摘要與命中結果，例如 VALIDATION_OVERVIEW。</summary>
    Target,

    /// <summary>系統層：組態、匯入批次與只給引擎用的表，這些表不在前三層的資料流裡。</summary>
    System
}

/// <summary>
/// 實體表在資料預覽與結構總覽的曝光程度。結構總覽依這個值決定列出哪些表，並標出哪些表可以逐列瀏覽。
/// </summary>
internal enum SchemaAudience
{
    /// <summary>可以逐列瀏覽，也列在結構總覽。這類是使用者在各步驟會直接用到的資料。</summary>
    DataView,

    /// <summary>出現在結構總覽，但不開放逐列瀏覽。這類是結果表與設定表，內容由摘要或專用頁面呈現。</summary>
    StructureOnly,

    /// <summary>只給系統用的表與暫存表，不出現在資料預覽與結構總覽。</summary>
    Hidden
}

/// <summary>
/// 資料表登錄的一筆：一張實體表對應的審計用名稱、層、曝光程度與中文說明。
/// </summary>
/// <param name="PhysicalName">實體表名，就是 CREATE TABLE 用的名稱。</param>
/// <param name="CanonicalName">審計用名稱，只用在資料表摘要的顯示，例如 PBC-GL、PBC-TB、GL，和全系統的資料名稱一致。
/// 這個名稱不當作 SQL 識別字，也不用在檔名。</param>
/// <param name="Layer">所屬的層：來源、暫存、報表三層之一，或 System。</param>
/// <param name="Audience">在資料預覽與結構總覽的曝光程度。</param>
/// <param name="Description">一句中文說明，寫用途或由來。</param>
internal sealed record SchemaTableEntry(
    string PhysicalName,
    string CanonicalName,
    SchemaLayer Layer,
    SchemaAudience Audience,
    string Description);

/// <summary>
/// 案件資料庫每一張實體表的登錄：審計用名稱、層、曝光程度與說明都只定義在這裡。
///
/// 每張表有兩個名稱。審計用名稱是資料預覽顯示的名稱，例如 PBC-GL、GL、ACCOUNT_MAPPING。
/// 實體表名從資料預覽的名稱轉寫而來，例如 <c>pbc_gl</c>、<c>gl</c>。
/// 這份登錄把兩套名稱並列，資料預覽才能用審計用名稱顯示。
///
/// 對外只有幾個查詢入口：<see cref="All"/>、<see cref="ByAudience"/>、<see cref="ResolveCanonical"/> 與 <see cref="TryGet"/>。
/// 內容全部寫在 <see cref="All"/> 這一張表裡，新增資料表時加一列即可，不必在各處加判斷。
/// 實體表要照 Infrastructure 的 SchemaSql 逐一登錄。漏登錄時，拿 sqlite_master 比對這份登錄的測試會失敗。
///
/// 完整性的計算、差異與明細是查詢時才算出來的結果，沒有存成資料表，所以不在這份登錄裡。
/// 它們由 ValidationProcedures 的 CTE 算出。
/// 查核期間內與期間外的分錄也沒有另建資料表，整理分錄時已在 <c>gl</c> 的 <c>is_excluded</c> 記下每筆分錄是否納入測試。
/// </summary>
internal static class JetSchemaCatalog
{
    /// <summary>
    /// GL 與 GL(未納入測試) 共用的分錄表名稱。程式要把這張表的名稱當成值傳遞時，用這個常數，不要直接寫字串 "gl"。
    /// 資料集種類的值也是 "gl"，用常數才分得出哪裡傳的是表名，見 GlExcludedPopulationReadGuardTests。
    /// </summary>
    public const string GlTableName = "gl";

    // 其他會當成值傳遞的表名。SQL 裡直接寫表名，不用常數，讀的人和核對母體條件的測試才認得出讀了哪張表。
    // 表名和資料集種類的值同字時（gl、tb、account_mapping），資料集種類仍由 DatasetKindNames 決定，不用這裡的常數。
    public const string PbcGlTableName = "pbc_gl";
    public const string PbcTbTableName = "pbc_tb";
    public const string TbTableName = "tb";
    public const string AccountMappingTableName = "account_mapping";
    public const string AuthorizedPreparerTableName = "authorized_preparer";
    public const string CalendarDayTableName = "calendar_day";
    public const string ValidationResultTableName = "validation_result";
    public const string PrescreenResultTableName = "prescreen_result";
    public const string FieldMappingTableName = "field_mapping";
    public const string FieldMappingPreviousTableName = "field_mapping_previous";
    public const string AccountCategoryTableName = "account_category";
    public const string AccountCategoryPathTableName = "account_category_path";
    public const string GlControlTotalTableName = "gl_control_total";
    public const string GlRdeValueTableName = "gl_rde_value";

    /// <summary>
    /// 登錄表：案件資料庫的每一張實體表剛好一列。順序大致照資料流：來源、暫存、報表、系統。
    /// </summary>
    public static readonly IReadOnlyList<SchemaTableEntry> All =
    [
        // ── Source：匯入的資料（DataView） ──────────────────
        new(PbcGlTableName, "PBC-GL", SchemaLayer.Source, SchemaAudience.DataView,
            "PBC-GL（匯入的總帳明細原樣，未經欄位配對整理）"),
        new(PbcTbTableName, "PBC-TB", SchemaLayer.Source, SchemaAudience.DataView,
            "PBC-TB(匯入的試算表原樣,未標準化)"),
        new(AccountMappingTableName, "ACCOUNT_MAPPING", SchemaLayer.Source, SchemaAudience.DataView,
            "科目 → 標準化分類對照(未預期借貸組合 / 科目配對分析所需)"),
        new(AuthorizedPreparerTableName, "AUTHORIZED_PREPARER", SchemaLayer.Source, SchemaAudience.DataView,
            "授權編製人員清單(非授權編製人員規則所需)"),
        new(CalendarDayTableName, "DATE_DIMENSION", SchemaLayer.Source, SchemaAudience.DataView,
            "日期維度:事務所假日 / 補班日(週末假日過帳核准規則所需)"),

        // ── Staging（ETL）：標準化後的 GL 分錄與 TB 餘額（DataView） ──────────────────
        new(GlTableName, "GL、GL(未納入測試)", SchemaLayer.Staging, SchemaAudience.DataView,
            "標準化分錄(由 PBC-GL 投影而來;同一張表依查核期間與過帳狀態分成 GL 與 GL(未納入測試))"),
        new(TbTableName, "TB", SchemaLayer.Staging, SchemaAudience.DataView,
            "標準化試算表餘額(本期變動額;完整性測試所需)"),

        // ── Target（Report）：測試結果摘要與命中（StructureOnly） ────────────────
        new(ValidationResultTableName, "VALIDATION_OVERVIEW", SchemaLayer.Target, SchemaAudience.StructureOnly,
            "資料驗證結果摘要(以摘要呈現,非逐列瀏覽)"),
        new(PrescreenResultTableName, "PRESCREEN_RESULT", SchemaLayer.Target, SchemaAudience.StructureOnly,
            "預篩選結果摘要(以摘要呈現,非逐列瀏覽)"),
        new("filter_hit", "FILTER_HITS", SchemaLayer.Target, SchemaAudience.StructureOnly,
            "進階篩選命中的行層落地(以高風險條件彙總與命中頁呈現)"),
        new("filter_hit_condition", "FILTER_HIT_CONDITIONS", SchemaLayer.Target, SchemaAudience.Hidden,
            "進階篩選命中傳票裡每筆分錄符合第幾組第幾條(只供傳票分錄的說明讀取,不在結構總覽列出)"),
        new("inf_sample", "INF_SAMPLE", SchemaLayer.Target, SchemaAudience.StructureOnly,
            "INF 抽樣抽中的分錄樣本(以專用頁呈現)"),

        // ── System：組態與匯入批次（StructureOnly） ────────────────────────────
        new(FieldMappingTableName, "FIELD_MAPPING_INFO", SchemaLayer.System, SchemaAudience.StructureOnly,
            "已完成的欄位對應(GL / TB 各一列;匯出底稿與 round-trip 所需)"),
        new(FieldMappingPreviousTableName, "FIELD_MAPPING_PREVIOUS", SchemaLayer.System, SchemaAudience.Hidden,
            "重新匯入前最後一次確認的欄位對應(GL / TB 各一列;只在重開案件時帶回草稿,不參與計算)"),
        new(AccountCategoryTableName, "ACCOUNT_CATEGORY", SchemaLayer.System, SchemaAudience.StructureOnly,
            "案件範圍的科目分類 ID、標籤、順序與審計語意角色"),
        new(AccountCategoryPathTableName, "ACCOUNT_CATEGORY_PATH", SchemaLayer.System, SchemaAudience.Hidden,
            "本地分類本身與所有下層的關係，供階層條件查詢使用"),
        new("filter_scenario", "FILTER_CRITERIA", SchemaLayer.System, SchemaAudience.StructureOnly,
            "使用者著作的進階篩選情境(條件樹)"),
        new("import_batch", "IMPORT_BATCH", SchemaLayer.System, SchemaAudience.StructureOnly,
            "匯入批次(每個資料集一筆;來源檔資訊與列數)"),
        new("import_batch_source", "IMPORT_BATCH_SOURCE", SchemaLayer.System, SchemaAudience.StructureOnly,
            "匯入批次的多來源明細(一個資料集可由多檔 / 多工作表組成)"),

        // ── System 與 Staging：只給系統用的表與暫存表（Hidden，完全不曝光） ──────
        new("field_info", "FIELD_INFO", SchemaLayer.System, SchemaAudience.Hidden,
            "Legacy 等價欄位定義(source / post-mapping target；供 internal facts port 使用)"),
        new("gl_rde_field", "GL_RDE_FIELD", SchemaLayer.System, SchemaAudience.Hidden,
            "GL 動態 RDE 的 stable field ID、來源、標籤、型別與順序"),
        new(GlControlTotalTableName, "GL_CONTROL_TOTAL", SchemaLayer.System, SchemaAudience.Hidden,
            "存入筆數與合計核對的控制總數(單列中間計算;投影時落地供 validate 對值)"),
        new("result_stale_state", "RESULT_STALE_STATE", SchemaLayer.System, SchemaAudience.Hidden,
            "上游資料修改後，驗證、預篩選與篩選結果的過期狀態"),
        new("project_setting", "PROJECT_SETTING", SchemaLayer.System, SchemaAudience.Hidden,
            "以案件資料庫為準的案件設定(查核期間、金額存放倍率、民國年選項、隨機種子、建案者、期末財報準備日與每週休息日)"),
        new("message_log", "MESSAGE_LOG", SchemaLayer.System, SchemaAudience.Hidden,
            "前端狀態與訊息的持久化(UX 輔助紀錄,非審計留痕)"),
        new("operation_log", "OPERATION_LOG", SchemaLayer.System, SchemaAudience.Hidden,
            "會改變或銷毀已保存審計資料之操作的最小 append-only 留痕"),
        new("schema_info", "SCHEMA_INFO", SchemaLayer.System, SchemaAudience.Hidden,
            "保存篩選資料的修訂編號、GL 日期提醒與授權編製人員清單的匯入資訊"),
        new("pbc_account_mapping", "ACCOUNT_MAPPING_PBC", SchemaLayer.Staging, SchemaAudience.Hidden,
            "科目配對匯入原貌暫存(實體表不曝光;accountMapping 以固定三欄有界預覽)"),
        new("pbc_authorized_preparer", "AUTHORIZED_PREPARER_PBC", SchemaLayer.Staging, SchemaAudience.Hidden,
            "授權編製人員匯入原貌暫存(投影至 AUTHORIZED_PREPARER 後即不再對外;ETL scratch)"),
        new(GlRdeValueTableName, "GL_RDE_VALUE", SchemaLayer.Staging, SchemaAudience.Hidden,
            "GL entry 的非空白 typed RDE 值(文字、日期或 scaled 金額)"),
    ];

    /// <summary>指定曝光程度的條目。</summary>
    public static IEnumerable<SchemaTableEntry> ByAudience(SchemaAudience audience) =>
        All.Where(entry => entry.Audience == audience);

    /// <summary>用實體表名找登錄的條目，大小寫要完全相同。沒有登錄的表回傳 false，也不會自己補一筆預設條目。</summary>
    public static bool TryGet(string physicalName, out SchemaTableEntry entry)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.PhysicalName, physicalName, StringComparison.Ordinal))
            {
                entry = candidate;
                return true;
            }
        }

        entry = null!;
        return false;
    }

    /// <summary>用實體表名找審計用名稱。沒有登錄的表回 null，要顯示什麼由呼叫端決定。</summary>
    public static string? ResolveCanonical(string physicalName) =>
        TryGet(physicalName, out var entry) ? entry.CanonicalName : null;
}
