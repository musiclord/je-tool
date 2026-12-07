namespace JET.Domain;

/// <summary>
/// 正式工作底稿可匯出的工作表名稱與固定順序。Application 用這份清單驗證前端送來的 payload，
/// Infrastructure 的 writer 也用同一份名稱建立工作表，免得各層各自維護字串。
/// </summary>
public static class WorkingPaperSheetCatalog
{
    public const string Cover = "資料預先整理之說明";
    public const string Intro = "JE WorkingPaper說明";
    public const string Completeness = "step1 完整性測試";
    public const string VoucherBalance = "step1-1 借貸不平測試";
    public const string PreparerSummary = "step1-2 分錄編製人員說明";
    public const string CompletenessDifference = "step1-3 完整性測試之差異說明";
    public const string InfSampling = "step2 可靠性測試";
    public const string HighRiskSummary = "step3 高風險條件彙總";
    public const string HighRiskVoucher = "step4 符合高風險條件傳票";
    public const string HighRiskVoucherDetail = "step4-1 符合高風險條件傳票明細";
    public const string PostClosingEntries = "step5 財務報表關帳後調整之分錄";
    public const string FieldInfo = "自動化工具-檔案欄位資訊";
    public const string CalendarInfo = "自動化工具-假期假日資訊";
    public const string AccountMapping = "自動化工具-科目配對資訊";

    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly<string>(
    [
        Cover,
        Intro,
        Completeness,
        VoucherBalance,
        PreparerSummary,
        CompletenessDifference,
        InfSampling,
        HighRiskSummary,
        HighRiskVoucher,
        HighRiskVoucherDetail,
        PostClosingEntries,
        FieldInfo,
        CalendarInfo,
        AccountMapping
    ]);
}

/// <summary>
/// 寫出工作底稿（WorkingPaper）所需的案件層資料。封面與各表表頭的公司名稱與測試期間取自這裡，
/// 金額顯示時用 <see cref="MoneyScale"/> 把 scaled 整數換算成顯示值。step1 的四張工作表在表頭寫出期末財報準備日（<see cref="PrepStartDate"/>）。
/// 正式底稿固定輸出完整的方法學工作表，使用者只選擇要納入哪些已儲存情境。
/// 驗證結果與篩選結果的參照必須先由 handler 確認是目前有效的版本再傳入，writer 不會自行挑選「最新」的一份。
/// <see cref="SampleSeed"/> 是這份驗證結果抽樣時實際用的隨機種子，取自驗證結果，寫在 Step 2 的 A4。
/// 這是只裝資料的 Domain 型別，和任何框架都無關。
/// </summary>
public sealed record WorkingPaperContext(
    string ProjectId,
    string CompanyName,
    string PeriodStart,
    string PeriodEnd,
    string? PrepStartDate,
    int MoneyScale,
    string ValidationResultId,
    long SampleSeed,
    string? ScenarioRevision,
    IReadOnlyList<int> ScenarioPositions,
    GlPopulationScope PopulationScope = GlPopulationScope.AuditPeriod,
    // 案件設定的每週休息日，週日是 0，週六是 6。null 表示沒有設定，底稿的週末表照預設寫週六、週日。
    IReadOnlyList<int>? NonWorkingDays = null);

/// <summary>匯出底稿時單張工作表的寫出統計，包括工作表名稱與資料列數。表頭與固定文字列不算在 RowsWritten 裡。</summary>
public sealed record SheetStat(string SheetName, long RowsWritten);

/// <summary>匯出底稿的整體寫出統計，包括總位元組數與各工作表的列數，回傳給前端在匯出完成時顯示。</summary>
public sealed record ExportStats(long BytesWritten, IReadOnlyList<SheetStat> SheetStats)
{
    /// <summary>依活頁簿的工作表順序，列出有儲存格文字超過 Excel 每格上限而截斷的工作表。沒有截斷時是空清單。</summary>
    public IReadOnlyList<TruncatedTextCells> TruncatedCellsBySheet { get; init; } = [];
}

/// <summary>匯出檔裡一張工作表有幾格文字因為超過 Excel 每格上限而截斷。</summary>
public sealed record TruncatedTextCells(string SheetName, int Count);

/// <summary>每完成一張底稿工作表後只供顯示的進度快照。</summary>
public sealed record WorkingPaperProgress(string SheetName, int SheetsCompleted, long RowsWritten)
{
    /// <summary>
    /// 剛寫完的工作表有幾列標了符合條件。只有最後一欄是符合標記的明細表有值，
    /// 例如條件篩選報告的「#Criteria Select n」。其他工作表，以及寫到一半時的回報，都是 null。
    /// </summary>
    public long? MarkedRows { get; init; }
}

/// <summary>
/// 全編製人員彙總的一列，供預篩選報告 R5 與匯出底稿 step1-2 使用，內容是編製人員、人工旗標、傳票筆數，以及借方與貸方金額的彙總（scaled 整數）。
/// 預篩選摘要用的 <see cref="PreparerSummaryRow"/> 只取 50 列，並帶人工筆數。
/// 這個型別則是完整的名單，照舊版依編製人員加人工旗標分列，所以同一位人員最多有三列：自動、人工與未判定。
/// <see cref="IsManual"/> 是 true 表示人工，false 表示自動，null 表示未判定。沒有配對人工傳票欄位時全部是 null，也就是一人一列。
/// </summary>
public sealed record PreparerSummaryExportRow(
    string CreatedBy,
    long EntryCount,
    long DebitTotalScaled,
    long CreditTotalScaled,
    bool? IsManual = null);

/// <summary>
/// 編製人員彙總的顯示名稱：建立人員空白的那一組，預篩選報告、工作底稿 Step 1-2 與畫面一律寫「（空白）」。
/// 畫面在 validate-step.js 與 overview-bi.js 也用同一個詞。
/// </summary>
public static class PreparerSummaryDisplay
{
    public const string BlankLabel = "（空白）";

    public static string NameOf(string? createdBy) =>
        string.IsNullOrWhiteSpace(createdBy) ? BlankLabel : createdBy;

    /// <summary>
    /// 人工旗標的寫法：照舊版 JET 寫「人工建立分錄」「自動拋轉分錄」，
    /// 預篩選報告 R5 與底稿 Step 1-2 用同一組字。
    /// </summary>
    public const string ManualEntryText = "人工建立分錄";

    public const string AutomaticEntryText = "自動拋轉分錄";

    public static string ManualText(bool isManual) => isManual ? ManualEntryText : AutomaticEntryText;
}

/// <summary>
/// 完整的全編製人員彙總查詢，供匯出底稿 step1-2 使用。人員的分組方式和預篩選的編製者彙總相同，但不限 50 列，
/// 因為 step1-2 要列出每一位編製人員。不同的 created_by 數量有限，大約是人員數加上自動拋轉傳票的類型，
/// 一般在數十到數百之間，所以不分頁，一次回傳完整清單。
/// 查詢結果的列型別和介面一起放在 Domain，實作放在 Infrastructure。
/// </summary>
public interface IPreparerSummaryExportRepository
{
    /// <summary>
    /// 編製人員彙總只算納入測試的分錄，範圍和 prescreen.run 的編製者彙總相同。
    /// 依據是整理分錄時存好的 <c>is_excluded</c>，所以 SQL 不用 periodStart 與 periodEnd 重新判斷期間。
    /// </summary>
    Task<IReadOnlyList<PreparerSummaryExportRow>> FetchAllAsync(
        string projectId,
        string periodStart,
        string periodEnd,
        CancellationToken cancellationToken);
}
