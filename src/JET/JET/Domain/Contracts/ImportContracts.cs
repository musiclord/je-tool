namespace JET.Domain;

/// <summary>欄位定義的四種欄位型態，分法照舊版。</summary>
internal enum LegacyFieldKind
{
    Text,
    Number,
    Date,
    Time
}

/// <summary>
/// reader 對單一非空白 cell 記下的欄位定義觀察值。TextLength 一律記錄正規化後的文字長度，
/// 之後同一欄因型態衝突降為 Text 時，仍取得到完整的最大長度。DecimalPlaces 只有 Number 才有值。
/// </summary>
internal sealed record TabularCellObservation(
    string FieldName,
    LegacyFieldKind Kind,
    int TextLength,
    int? DecimalPlaces);

/// <summary>
/// 一列原始匯入資料。Values 只含非空白的 cell，key 是正規化後的來源標頭。
/// SourceRowNumber 是來源檔裡的實際列號，標頭是第 1 列，所以錯誤訊息的列號和使用者在檔案裡看到的一致。
/// </summary>
public sealed record StagingRow(
    int SourceRowNumber,
    IReadOnlyDictionary<string, string> Values)
{
    /// <summary>和 Values 同一列的非空白 cell 型態證據，空白 cell 不會產生 observation。</summary>
    internal IReadOnlyList<TabularCellObservation> FieldObservations { get; init; } = [];

    /// <summary>文字檔這一列有用引號包住、內含換行的欄位。其他格式一律是 false。</summary>
    internal bool HasQuotedLineBreak { get; init; }

    internal StagingRow(
        int sourceRowNumber,
        IReadOnlyDictionary<string, string> values,
        IReadOnlyList<TabularCellObservation> fieldObservations)
        : this(sourceRowNumber, values)
    {
        FieldObservations = fieldObservations;
    }
}

/// <summary>
/// 批次內單一來源的描述（寫入 import_batch_source）。
/// FilePath 只在這次讀檔時使用。FileName 是只取最後一段的檔名，可以存進資料庫並顯示在畫面上。
/// SheetName、EncodingName 與 Delimiter 記錄呼叫時指定的值，null 表示交給偵測流程判定。
/// HeaderRow 是使用者指定的「欄名在第幾列」（從 1 起算），沒有指定或指定第 1 列時是 null。
/// 它和其他選項一樣跟著來源儲存，匯入回應與重開案件時都會帶回去，使用者才看得出這份來源是怎麼讀的。
/// </summary>
public sealed record ImportSourceDescriptor(
    string FilePath,
    string FileName,
    string? SheetName,
    string? EncodingName,
    string? Delimiter,
    int? HeaderRow = null);

/// <summary>
/// 把 host 提供的顯示名稱整理成只有最後一段的檔名。呼叫端傳入的 fileName 不能用來決定路徑，
/// 即使帶了目錄也只取最後一段。這一段無效時，改用實際讀檔路徑的最後一段。
/// </summary>
internal static class ImportSourceFileName
{
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    internal static ImportSourceDescriptor Normalize(ImportSourceDescriptor source) =>
        source with { FileName = Resolve(source.FilePath, source.FileName) };

    internal static string Resolve(string filePath, string? suggestedFileName)
    {
        var leafName = TryGetLeafName(suggestedFileName) ?? TryGetLeafName(filePath);
        if (leafName is null)
        {
            throw new JetActionException(
                JetErrorCodes.InvalidPayload,
                "來源檔案名稱無效。");
        }

        return leafName;
    }

    private static string? TryGetLeafName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            var leafName = Path.GetFileName(value.Trim());
            return string.IsNullOrWhiteSpace(leafName)
                || leafName is "." or ".."
                || leafName.IndexOfAny(InvalidFileNameChars) >= 0
                    ? null
                    : leafName;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>
/// 同一個匯入 action 裡的一個來源。Columns 是 reader 讀出的有界標頭結果，Rows 維持串流，
/// 由 provider repository 在整批共用的 transaction 裡依序讀取。
/// </summary>
public sealed record ImportSourceInput(
    ImportSourceDescriptor Source,
    IReadOnlyList<string> Columns,
    IAsyncEnumerable<StagingRow> Rows);

/// <summary>批次裡單一來源已儲存的資訊，也就是回應裡 sources 的形狀。HeaderRow 的說明見 <see cref="ImportSourceDescriptor"/>。</summary>
public sealed record ImportSourceInfo(
    int SourceNo,
    string FileName,
    string? SheetName,
    string? Encoding,
    string? Delimiter,
    int RowCount,
    DateTimeOffset ImportedUtc,
    int? HeaderRow = null);

/// <summary>
/// 匯入批次。一個 GL 或 TB 資料集對應一個批次，可以由多個來源組成。
/// SourceFileName 是第一個來源的檔名，只供顯示，完整的來源清單以 Sources 為準。
/// </summary>
public sealed record ImportBatchInfo(
    string BatchId,
    DatasetKind Kind,
    string SourceFileName,
    DateTimeOffset ImportedUtc,
    int RowCount,
    IReadOnlyList<string> Columns,
    IReadOnlyList<ImportSourceInfo> Sources);

/// <summary>匯入（replace 或 append）的結果，包含批次最新狀態與本次實際寫入的列數。</summary>
public sealed record ImportBatchResult(
    ImportBatchInfo Batch,
    int AddedRowCount);

/// <summary>
/// 單一表格來源的讀取請求，對應 import.*.fromFile 的選填欄位。
/// SheetName 選取 .xlsx、.xlsm 或 .xls 的工作表，或 Access .mdb、.accdb 的一般資料表。
/// EncodingName 和 Delimiter 只對 .csv 或 .txt 有效，
/// null 表示交給 reader 偵測。欄位是否適用由 handler 驗證，reader 只負責讀取。
/// LeadingRowsToSkip 在 Excel 以實際列號計算，在文字檔以記錄計算，兩者都包含空白列。一般匯入的「欄名在第幾列」
/// 由 handler 換算成這個值，欄名在第 N 列就是略過 N-1 列。Access 讀取器不使用它。
/// FixedLeadingRows 表示略過的列數是匯入版面固定的，使用者沒有在畫面上指定欄名列，例如行事曆範本的欄名在第 2 列、
/// 科目配對舊範本在第 3 列。這時找不到欄名，仍照舊回報檔案或工作表是空的，因為畫面上沒有欄名列可以讓使用者修改。
/// </summary>
public sealed record TabularSourceRequest(
    string FilePath,
    string? SheetName = null,
    string? EncodingName = null,
    char? Delimiter = null,
    int LeadingRowsToSkip = 0,
    bool FixedLeadingRows = false)
{
    /// <summary>
    /// 呼叫端要知道有多少儲存格有公式、卻沒有存計算結果時傳入。只有讀資料列時計數，讀欄名時不計，
    /// 所以同一個請求先讀欄名再讀資料列也不會重複計算。null 表示不計數。
    /// </summary>
    public FormulaWithoutResultTally? FormulasWithoutResult { get; init; }
}

/// <summary>
/// 一個來源裡有公式、卻沒有存計算結果的儲存格（有公式 f、沒有值 v）。讀取器不重算公式，這些格子會讀成空白。
/// 這裡記下格數與第一格的位置，讓匯入結果提醒使用者先用 Excel 開檔存檔再匯入。略過的標題列不計入。
/// </summary>
public sealed class FormulaWithoutResultTally
{
    public int Count { get; private set; }

    /// <summary>第一格所在的工作表。</summary>
    public string? SheetName { get; private set; }

    /// <summary>第一格的位址，例如 C5。</summary>
    public string? FirstCell { get; private set; }

    public void Observe(string sheetName, string cellAddress)
    {
        Count++;
        if (FirstCell is null)
        {
            SheetName = sheetName;
            FirstCell = cellAddress;
        }
    }
}

/// <summary>
/// 單一工作表或 Access 一般資料表的檢視結果，空工作表的 Columns 是空清單。
/// RowCountEstimate 是 import.inspectFile 依 Open XML dimension 推估的資料列數，
/// 可能已經過時，只能用來顯示，不能拿來驗證。沒有估計值的來源（包括 Access）回傳 null。
/// </summary>
public sealed record WorksheetInspection(
    string Name,
    IReadOnlyList<string> Columns,
    int? RowCountEstimate = null);

/// <summary>給使用者看的來源檔提醒文字，檢視與預覽共用，前端照原樣顯示。</summary>
public static class TabularSourceNotices
{
    /// <summary>
    /// 文字檔只讀到一欄時的提醒，報表格式的文字檔多半會出現這個提醒。它只是提醒，匯入照常進行。
    /// 標題列在欄名前面時，用待匯入清單的「欄名在第幾列」就能處理。只有用空白對齊的報表格式，才需要先在 Excel 整理。
    /// </summary>
    public const string SingleColumn =
        "只讀到一欄，請確認「欄名在第幾列」，" +
        "或先在 Excel 整理成第一列是欄名、一列一筆資料的表格再匯入。";

    /// <summary>
    /// 預覽讀到的列裡有公式、卻沒有存計算結果的儲存格。預覽只讀前幾列，格數只算讀到的部分，
    /// 正式匯入時另有涵蓋整個來源的提醒。沒有這種格子時回傳 null。
    /// </summary>
    public static string? FormulaWithoutResult(FormulaWithoutResultTally tally) =>
        tally is { Count: > 0, SheetName: { } sheetName, FirstCell: { } firstCell }
            ? $"預覽的列裡有 {CountText.Format(tally.Count)} 個公式儲存格沒有計算結果（第一格是工作表「{sheetName}」的 {firstCell}），會讀成空白。"
                + "請用 Excel 開啟並存檔後再匯入。"
            : null;
}

/// <summary>
/// 匯入前的唯讀檔案檢視（import.inspectFile）。
/// Excel 各種支援格式與 Access 由 Worksheets 列出工作表或一般資料表，其餘欄位是 null。
/// .csv 或 .txt 的 Columns 和 Encoding 有值，
/// Delimiter 是偵測結果（單欄檔是 null），Worksheets 是 null。
/// Notices 是給使用者看的提醒，例如文字檔只讀到一欄時提示可能是報表格式。沒有提醒時是 null 或空清單。
/// </summary>
public sealed record TabularFileInspection(
    string FileType,
    IReadOnlyList<WorksheetInspection>? Worksheets,
    IReadOnlyList<string>? Columns,
    string? Encoding,
    string? Delimiter,
    IReadOnlyList<string>? Notices = null);

/// <summary>
/// 表格檔案讀取器。逐列串流由各格式 reader 實作，handler 透過共用契約匯入，
/// 不把檔案結構檢視或有界預覽當成完整匯入。
/// </summary>
public interface ITabularFileReader
{
    // Excel 的 LeadingRowsToSkip 是實際列數，文字檔是記錄數，兩者都包含空白列。Open XML、二進位與文字檔讀取器的算法必須一致。
    // 略過之後仍取第一個有內容的列當欄名，略過範圍不會依有內容的列數重新計算。
    bool Supports(string filePath);

    Task<IReadOnlyList<string>> ReadColumnsAsync(TabularSourceRequest request, CancellationToken cancellationToken);

    IAsyncEnumerable<StagingRow> ReadRowsAsync(TabularSourceRequest request, CancellationToken cancellationToken);

    /// <summary>唯讀檢視檔案結構，包含工作表清單、欄名、偵測到的編碼與分隔符。這個方法沒有副作用，也不回傳資料列。</summary>
    Task<TabularFileInspection> InspectAsync(string filePath, CancellationToken cancellationToken);

    /// <summary>
    /// 其他程式（例如 Excel）是否正開著這個檔案並可能寫入。讀檔照樣進行，讀到的是最後一次存檔的內容，
    /// 匯入結果會依這個判斷提醒使用者，還沒存檔的修改沒有匯入。判斷不了時回傳 false。
    /// </summary>
    bool IsOpenElsewhere(string filePath) => false;
}

public interface IImportRepository
{

    /// <summary>
    /// 以 replace 語意整批匯入一到多個來源，結果只會是全部完成或全部不生效。所有來源共用一個 provider transaction，
    /// 任一來源失敗時，批次維持呼叫前的完整狀態。
    /// </summary>
    Task<ImportBatchResult> ReplaceBatchAsync(
        string projectId,
        DatasetKind kind,
        IReadOnlyList<ImportSourceInput> sources,
        CancellationToken cancellationToken);

    /// <summary>
    /// 以 append 語意整批加入一到多個來源，結果只會是全部完成或全部不生效。
    /// 所有來源的寫入，和讓下游結果失效的動作，共用同一個 provider transaction。
    /// </summary>
    Task<ImportBatchResult> AppendToBatchAsync(
        string projectId,
        DatasetKind kind,
        IReadOnlyList<ImportSourceInput> sources,
        CancellationToken cancellationToken);

    Task<ImportBatchInfo?> GetLatestBatchAsync(
        string projectId,
        DatasetKind kind,
        CancellationToken cancellationToken);
}

public interface IProjectDatabaseInitializer
{
    /// <summary>
    /// 沒有資料庫就建立資料表，已經建好的只檢查版本。這個多載不寫入以案件資料庫為準的案件設定，
    /// 只給直接讀寫資料表、不經過開啟案件的程式使用。建立案件時改用另一個多傳設定的多載。
    /// </summary>
    Task EnsureCreatedAsync(string projectId, CancellationToken cancellationToken);

    /// <summary>
    /// 建立案件時呼叫。沒有資料庫就建立，並在建表的同一個交易裡寫入 <paramref name="settings"/>，
    /// 讓建好的案件資料庫一定有案件設定。已經建好的只檢查版本。
    /// </summary>
    Task EnsureCreatedAsync(string projectId, ProtectedProjectSettings settings, CancellationToken cancellationToken);

    /// <summary>
    /// 檢查既有案件的資料庫，但不傳入案件設定。開啟案件時呼叫的是另一個傳入 settingsIfCreating 的多載。
    /// SQLite 的實作要求資料庫已經建好而且是現行版本，不會建立新的資料庫。
    /// 例外是上一次建立案件在建好資料庫之前就中斷，這時 SQLite 的實作會在這裡建好資料表，但不寫入案件設定。
    /// 要一併寫入案件設定時，改用傳入 settingsIfCreating 的多載。
    /// 實作沒有覆寫這個方法時，預設呼叫 <see cref="EnsureCreatedAsync(string, CancellationToken)"/>，資料庫不存在就直接建立。
    /// </summary>
    Task EnsureExistingAsync(string projectId, CancellationToken cancellationToken) =>
        EnsureCreatedAsync(projectId, cancellationToken);

    /// <summary>
    /// 開啟案件時呼叫，行為和不傳設定的多載相同。只有上一次建立案件在建好資料庫之前中斷、要在這裡把資料庫建完時，
    /// 才呼叫 <paramref name="settingsIfCreating"/> 取得案件設定，並在建表的同一個交易裡寫入。
    /// </summary>
    Task EnsureExistingAsync(
        string projectId,
        Func<CancellationToken, Task<ProtectedProjectSettings>> settingsIfCreating,
        CancellationToken cancellationToken);
}

/// <summary>
/// 讀取案件資料庫記錄的案件設定（見 <see cref="ProtectedProjectSettings"/>）。修改期末財報準備日與每週休息日時，
/// 由清除相依結果的同一個交易寫入，這個介面只負責讀取。
/// </summary>
public interface IProjectSettingStore
{
    /// <summary>資料庫沒有這一列設定，或記的值不合法時，回報資料庫損壞的訊息。這時不會改用設定檔的值補上。</summary>
    Task<ProtectedProjectSettings> ReadAsync(string projectId, CancellationToken cancellationToken);
}

/// <summary>
/// 永久刪除某個案件的資料庫，和 <see cref="IProjectDatabaseInitializer"/> 相對應。SQLite 的實作刪除案件資料夾裡的資料庫檔。
/// project.delete 依被刪案件的資料庫種類，取用對應資料庫組裡的實作。
/// </summary>
public interface IProjectDatabaseDeleter
{
    Task DeleteAsync(string projectId, CancellationToken cancellationToken);
}
