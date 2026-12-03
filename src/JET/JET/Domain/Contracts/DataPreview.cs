namespace JET.Domain;

/// <summary>
/// 使用者資料預覽（query.dataPreview）的業務資料集白名單。
/// 和 dev 檢視不同，這裡不會露出實際的資料表名稱，只開放使用者在各步驟會用到的資料。
/// </summary>
public enum DataPreviewDataset
{
    PbcGl,
    PbcTb,
    Gl,
    GlExcluded,
    Tb,
    AccountMapping,
    AuthorizedPreparer,

    /// <summary>DATE_DIMENSION：假日與補班日（calendar_day）。</summary>
    Calendar,

    /// <summary>資料庫結構總覽，內容全部依 <c>JetSchemaCatalog</c> 的 metadata 產生，沒有讀取任何資料表的列資料。</summary>
    SchemaOverview
}

public static class DataPreviewDatasetNames
{
    public static bool TryParse(string? wireName, out DataPreviewDataset dataset)
    {
        switch (wireName)
        {
            case "pbcGl":
                dataset = DataPreviewDataset.PbcGl;
                return true;
            case "pbcTb":
                dataset = DataPreviewDataset.PbcTb;
                return true;
            case "gl":
                dataset = DataPreviewDataset.Gl;
                return true;
            case "glExcluded":
                dataset = DataPreviewDataset.GlExcluded;
                return true;
            case "tb":
                dataset = DataPreviewDataset.Tb;
                return true;
            case "accountMapping":
                dataset = DataPreviewDataset.AccountMapping;
                return true;
            case "authorizedPreparer":
                dataset = DataPreviewDataset.AuthorizedPreparer;
                return true;
            case "calendar":
                dataset = DataPreviewDataset.Calendar;
                return true;
            case "schemaOverview":
                dataset = DataPreviewDataset.SchemaOverview;
                return true;
            default:
                dataset = default;
                return false;
        }
    }
}

/// <summary>
/// GL(未納入測試) 每一列的未納入原因。日期不符的情形分成前四種，各自標示、各自計數，
/// 資料預覽可以只看其中一種。這些原因只用來標示與計數，不會影響 GL 的範圍與測試結果。
/// </summary>
public enum GlExclusionReason
{
    BlankGlDate,
    UnrecognizedGlDate,
    BeforePeriod,
    AfterPeriod,
    PostingStatus
}

public static class GlExclusionReasonNames
{
    public static bool TryParse(string? wireName, out GlExclusionReason reason)
    {
        switch (wireName)
        {
            case "blankGlDate":
                reason = GlExclusionReason.BlankGlDate;
                return true;
            case "unrecognizedGlDate":
                reason = GlExclusionReason.UnrecognizedGlDate;
                return true;
            case "beforePeriod":
                reason = GlExclusionReason.BeforePeriod;
                return true;
            case "afterPeriod":
                reason = GlExclusionReason.AfterPeriod;
                return true;
            case "postingStatus":
                reason = GlExclusionReason.PostingStatus;
                return true;
            default:
                reason = default;
                return false;
        }
    }

    public static string ToWireName(GlExclusionReason reason) => reason switch
    {
        GlExclusionReason.BlankGlDate => "blankGlDate",
        GlExclusionReason.UnrecognizedGlDate => "unrecognizedGlDate",
        GlExclusionReason.BeforePeriod => "beforePeriod",
        GlExclusionReason.AfterPeriod => "afterPeriod",
        GlExclusionReason.PostingStatus => "postingStatus",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "未知的 GL 未納入原因。")
    };
}

/// <summary>各資料集專屬統計的基底型別，子型別只有固定的幾種。</summary>
public abstract record DataPreviewStats;

/// <summary>
/// gl（GL）的概況統計，供使用者在進階條件篩選設定條件時參考。
/// 金額是 ABS(amount_scaled) 換算後的顯示值，因為篩選的數值區間比較的就是絕對值。
/// </summary>
public sealed record GlPreviewStats(
    decimal AmountAbsMin,
    decimal AmountAbsMax,
    string? GlDateMin,
    string? GlDateMax,
    long VoucherCount) : DataPreviewStats;

/// <summary>
/// GL(未納入測試) 這個資料集（glExcluded）五種未納入原因各自的筆數，原因之間互斥。資料集是空的時候，五個數字仍明確寫成 0。
/// 只看一種原因時，這五個數字仍描述全部未納入測試的分錄。
/// </summary>
public sealed record GlExcludedPreviewStats(
    long BlankGlDateCount,
    long UnrecognizedGlDateCount,
    long BeforePeriodCount,
    long AfterPeriodCount,
    long PostingStatusCount) : DataPreviewStats
{
    public long CountOf(GlExclusionReason reason) => reason switch
    {
        GlExclusionReason.BlankGlDate => BlankGlDateCount,
        GlExclusionReason.UnrecognizedGlDate => UnrecognizedGlDateCount,
        GlExclusionReason.BeforePeriod => BeforePeriodCount,
        GlExclusionReason.AfterPeriod => AfterPeriodCount,
        GlExclusionReason.PostingStatus => PostingStatusCount,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "未知的 GL 未納入原因。")
    };
}

/// <summary>資料預覽 GL 與 GL(未納入測試) 一欄的值從哪裡讀，讀出後怎麼轉成回應的字串。</summary>
public enum DataPreviewGlValueSource
{
    /// <summary>分錄表的文字或日期欄，原樣讀出。</summary>
    EntryText,

    /// <summary>分錄表存的金額整數，換算成金額。</summary>
    EntryAmount,

    /// <summary>分錄表的人工或自動判定，讀成 manual 或 automatic，沒有判定時是 null。</summary>
    EntryManualAuto,

    /// <summary>分錄表的未納入原因，讀成五種原因的回應值。</summary>
    EntryExclusionReason,

    /// <summary>攸關資料元素的值，依欄位型別讀成文字、日期或金額，這筆分錄沒有值時是 null。</summary>
    Rde
}

/// <summary>
/// 資料預覽 GL 與 GL(未納入測試) 的一欄。Key 是這一欄在回應 columns 裡的識別，Label 和報告上的配對後欄位名稱相同，ValueType 是
/// <see cref="RdeFieldValueTypeNames"/> 的 text、date 或 amount。Storage 是分錄表的欄名，攸關資料元素欄位則是它的 field_id。
/// 欄位清單由 <see cref="DataPreviewGlColumns"/> 依已確認的配對產生。
/// </summary>
public sealed record DataPreviewGlColumn(
    string Key,
    string Label,
    string ValueType,
    DataPreviewGlValueSource Source,
    string Storage);

/// <summary>
/// 筆數有上限的預覽結果。回傳的列數不超過 limit，每一格都轉成字串，資料庫的 NULL 轉成 null。
/// 一般資料集沒有資料時，回傳空的 Columns 與 Rows，TotalCount 為 0，這不算錯誤。
/// glExcluded 沒有資料時，仍保留依配對算出的 Columns，Stats 也照樣回傳，各項都是 0。
/// TotalCount 與 Stats 只在第一頁（offset 0）計算，之後的頁都是 null，由畫面沿用第一頁的數字。
/// glExcluded 只看一種原因時，TotalCount 是這種原因的筆數。
/// GL 與 GL(未納入測試) 另外帶 ColumnDetails，依 Columns 的順序寫出每欄的名稱與型別，其他資料集則是 null。
/// 金額欄是存下的整數除以 MoneyScale 得到的精確十進位字串，過程不經過浮點數，顯示成四位小數由畫面處理。
/// </summary>
public sealed record DataPreviewResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    long? TotalCount,
    DataPreviewStats? Stats,
    IReadOnlyList<DataPreviewGlColumn>? ColumnDetails = null);

public interface IDataPreviewRepository
{
    /// <param name="exclusionReason">只用於 <see cref="DataPreviewDataset.GlExcluded"/>，只回傳這種原因的分錄。</param>
    /// <param name="glColumns">
    /// 查詢 GL 與 GL(未納入測試) 時必須提供，內容是依已確認的配對算出的欄位（<see cref="DataPreviewGlColumns"/>），repository 照這份欄位產生查詢。
    /// 其他資料集不使用這個參數。
    /// </param>
    Task<DataPreviewResult> GetPreviewAsync(
        string projectId,
        DataPreviewDataset dataset,
        int moneyScale,
        int limit,
        CancellationToken cancellationToken,
        int offset = 0,
        GlExclusionReason? exclusionReason = null,
        IReadOnlyList<DataPreviewGlColumn>? glColumns = null);
}
