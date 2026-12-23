namespace JET.Domain;

/// <summary>
/// 案件的 metadata，存成案件位置底下的 {projectId}/project.json。
/// ProjectCode 和 ClientName 是選填的顯示資訊，沒有提供時存成空字串。ProjectId 仍是必填，它同時是案件名稱與識別碼。
/// 日期一律存成 "yyyy-MM-dd" 字串，避免序列化時因時區產生歧義。
/// SchemaVersion 是案件設定檔的格式版本。比 <see cref="CurrentSchemaVersion"/> 舊的案件讀取時明確拒絕，
/// 請使用者刪除後重建。比它新的案件是較新版本的 JET 寫過的，請使用者改用較新版本開啟。
/// DatabaseProvider 標示會計資料存在哪種資料庫，只接受 "sqlite"。設定檔一定會寫明這一欄，缺少時視為設定檔損壞。
/// 標示為 "duckdb" 或 "sqlServer" 的案件，案件清單不列出，JET 也不動它們的資料夾。
/// SampleSeed 是每個案件自己的 INF 抽樣種子，建立案件時隨機產生一次，之後不再改變。
/// SampleSeedVersion 是 INF 抽樣演算法的版本。兩者都在建立案件時寫入，缺任一欄位或版本不對都視為設定檔損壞，
/// 讀取 project.json 時明確拒絕，不會改用固定種子或其他排序方式。
/// CalendarImported 是存在設定檔裡的標記，表示日期檔曾經成功匯入並取代原有內容。新案件一律明確寫 false，
/// 才分得出合法的零筆匯入和從未匯入。缺欄位時一律視為尚未匯入。
/// 第 2 版設定檔可能帶有進位方式 roundingMode 欄位。金額的進位方式固定由 MoneyScaling 決定，各案件不能另外設定，
/// 所以讀取時忽略這一欄，存檔時也不寫出。
/// </summary>
public sealed record ProjectDocument(
    string ProjectId,
    string ProjectCode,
    string ClientName,
    string OperatorId,
    string PeriodStart,
    string PeriodEnd,
    string? LastAccountingPeriodDate,
    int MoneyScale,
    DateTimeOffset CreatedUtc,
    int CurrentStep,
    int SchemaVersion,
    string DatabaseProvider = ProjectDocument.DefaultDatabaseProvider,
    bool RocDateEnabled = true,
    DateTimeOffset? LastOpenedUtc = null,
    IReadOnlyList<int>? NonWorkingDays = null,
    long? SampleSeed = null,
    int? SampleSeedVersion = null,
    bool? CalendarImported = null)
{
    public const int DefaultMoneyScale = 10_000;
    /// <summary>
    /// 案件設定檔的格式版本。比它舊的設定檔會拒絕讀取。
    /// 之後如果改了設定檔的格式，仍要能讀第 2 版的設定檔。
    /// </summary>
    public const int CurrentSchemaVersion = 2;
    public const string DefaultDatabaseProvider = "sqlite";

    /// <summary>INF 抽樣種子的上界 2147483647，也就是模數。種子不含這個值，範圍是 1 到 2147483646。</summary>
    public const long SampleSeedExclusiveUpperBound = 2147483647;

    /// <summary>日期解析選項。RocDateEnabled 缺欄位時預設 true，民國年日期照樣能解析。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateParseOptions DateParseOptions => new(RocDateEnabled);

    /// <summary>
    /// 設定檔版本比目前版本舊時拒絕開啟，訊息請使用者刪除後重建。
    /// 比目前版本新，表示是較新版本的 JET 寫過的案件，同樣拒絕開啟，訊息請使用者改用較新版本。
    /// </summary>
    internal void RequireCurrentSchemaVersion(string projectName)
    {
        if (SchemaVersion > CurrentSchemaVersion)
        {
            throw new JetActionException(JetErrorCodes.InvalidProjectSchema, ProjectFolderMessages.NewerVersionProject(projectName));
        }

        if (SchemaVersion < CurrentSchemaVersion)
        {
            throw new JetActionException(JetErrorCodes.InvalidProjectSchema, ProjectFolderMessages.OldVersionProject(projectName));
        }
    }

    /// <summary>
    /// 建立新案件的設定內容，只做 Domain 這一層的事。時間、亂數種子、資料庫種類、名稱與路徑由呼叫端傳入，
    /// 資料庫結構、鎖與 session 也由外層處理。這裡只套用期間、金額、日期與抽樣相關的預設值，期間的先後順序不在這裡檢查。
    /// </summary>
    internal static ProjectDocument CreateNew(
        string projectId,
        string projectCode,
        string clientName,
        string operatorId,
        string periodStart,
        string periodEnd,
        string? lastAccountingPeriodDate,
        string databaseProvider,
        DateTimeOffset createdUtc,
        long sampleSeed,
        int sampleSeedVersion) =>
        new(
            projectId,
            projectCode,
            clientName,
            operatorId,
            periodStart,
            periodEnd,
            lastAccountingPeriodDate,
            DefaultMoneyScale,
            createdUtc,
            CurrentStep: 1,
            CurrentSchemaVersion,
            databaseProvider)
        {
            SampleSeed = sampleSeed,
            SampleSeedVersion = sampleSeedVersion,
            CalendarImported = false
        };
}

/// <summary>案件清單的本機讀取結果。讀不到文件時只保留識別碼與可供使用者復原的錯誤。</summary>
public sealed record ProjectStoreEntry(
    string ProjectId,
    ProjectDocument? Document,
    string? ReadErrorCode = null,
    string? ReadErrorMessage = null);

/// <summary>
/// 管理每個案件的設定檔 project.json，內容是 <see cref="ProjectDocument"/>：建立、列出、讀取、儲存與刪除。
/// GL、TB 等會計資料存在案件資料庫，不經過這個介面讀寫，只有刪除案件時會連同案件資料夾一起刪掉。
/// </summary>
public interface IProjectStore
{
    /// <summary>
    /// 以原子操作發布新案件。相同 projectId 已存在時，丟出 <see cref="ProjectStoreCollisionException"/>。
    /// 呼叫端再依建立請求的名稱是不是使用者取的，決定錯誤能不能指到 payload 欄位。
    /// </summary>
    Task CreateAsync(ProjectDocument document, CancellationToken cancellationToken);

    Task<IReadOnlyList<ProjectDocument>> ListAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ProjectStoreEntry>> ListEntriesAsync(CancellationToken cancellationToken);

    Task<ProjectDocument?> FindAsync(string projectId, CancellationToken cancellationToken);

    Task SaveAsync(ProjectDocument document, CancellationToken cancellationToken);

    /// <summary>永久刪除案件資料夾，包含 project.json 與 jet.db，刪除後無法復原。資料庫由 deleter 另外清除，見 project.delete。</summary>
    Task DeleteAsync(string projectId, CancellationToken cancellationToken);

    /// <summary>
    /// 設定檔讀不出來時，只為了刪除案件而判斷它是不是 SQLite 案件。原始設定檔有記錄就照記錄，沒有記錄時看資料夾裡有沒有資料庫檔。
    /// 記錄的是其他資料庫，或判斷不出來時，回傳 null。
    /// </summary>
    Task<string?> FindLocalDatabaseProviderAsync(string projectId, CancellationToken cancellationToken)
        => Task.FromResult<string?>(null);

    /// <summary>
    /// 這個名稱的資料夾是不是 DuckDB 或 SQL Server 案件：設定檔記錄了 SQLite 以外的種類，
    /// 或沒有記錄種類、資料夾裡只有 DuckDB 資料庫檔。這類案件不列在案件清單，JET 也不動它的資料夾。
    /// 列出案件清單，以及建立案件時遇到同名資料夾，都用這一個判斷。判斷不出來時回傳 false。
    /// </summary>
    Task<bool> IsRetiredProviderCaseAsync(string projectId, CancellationToken cancellationToken)
        => Task.FromResult(false);

    /// <summary>
    /// 案件建立完成、資料庫建好之後呼叫，刪掉和設定檔一起發布的「建立中」標記。
    /// 沒有使用這種標記的實作不必做任何事。
    /// </summary>
    Task CompleteCreateAsync(string projectId, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// <see cref="IProjectStore"/> 建立案件時，如果同一個 projectId 已經存在，就丟出這個例外。
/// 它不指出是畫面上的哪個欄位，也不帶回應要用的錯誤碼。
/// </summary>
public sealed class ProjectStoreCollisionException(string projectId)
    : Exception($"Project '{projectId}' already exists.")
{
    public string ProjectId { get; } = projectId;
}
