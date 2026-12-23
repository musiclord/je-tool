namespace JET.Domain;

/// <summary>
/// 案件資料夾內由 JET 產生的報告種類，也是匯出進度事件的產物種類。<see cref="AccountMapping"/>
/// 只用在科目配對範本匯出的進度事件。這份範本是給使用者填寫的工作檔，所以不會列進報告清單。
/// </summary>
public enum ReportKind
{
    ValidationReport,
    AccountMapping,
    InfReport,
    PrescreenReport,
    CriteriaSelectionReport,
    WorkingPaper
}

/// <summary>
/// 報告種類寫進索引時用的固定字串。索引不直接序列化 enum，避免成員順序改動後把既有的值變成數字。
/// </summary>
public static class ReportKindValues
{
    public const string ValidationReport = "validationReport";
    public const string AccountMapping = "accountMapping";
    public const string InfReport = "infReport";
    public const string PrescreenReport = "prescreenReport";
    public const string CriteriaSelectionReport = "criteriaSelectionReport";
    public const string WorkingPaper = "workingPaper";

    public static string ToValue(ReportKind kind) => kind switch
    {
        ReportKind.ValidationReport => ValidationReport,
        ReportKind.AccountMapping => AccountMapping,
        ReportKind.InfReport => InfReport,
        ReportKind.PrescreenReport => PrescreenReport,
        ReportKind.CriteriaSelectionReport => CriteriaSelectionReport,
        ReportKind.WorkingPaper => WorkingPaper,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知的報告產物種類。")
    };

    public static bool TryParse(string? value, out ReportKind kind)
    {
        kind = value switch
        {
            ValidationReport => ReportKind.ValidationReport,
            AccountMapping => ReportKind.AccountMapping,
            InfReport => ReportKind.InfReport,
            PrescreenReport => ReportKind.PrescreenReport,
            CriteriaSelectionReport => ReportKind.CriteriaSelectionReport,
            WorkingPaper => ReportKind.WorkingPaper,
            _ => default
        };

        return value is ValidationReport
            or AccountMapping
            or InfReport
            or PrescreenReport
            or CriteriaSelectionReport
            or WorkingPaper;
    }
}

/// <summary>
/// 列出報告時，磁碟上的檔案和 JET 紀錄比對的結果。這個結果只用來在畫面上提示，不會擋下任何操作。
/// 使用者在 JET 之外改了或刪了檔案時，重新匯出就好。
/// </summary>
public enum ReportFileState
{
    AsPublished,
    ModifiedOutside,
    Missing
}

public static class ReportFileStateValues
{
    public const string AsPublished = "asPublished";
    public const string ModifiedOutside = "modifiedOutside";
    public const string Missing = "missing";

    public static string ToValue(ReportFileState state) => state switch
    {
        ReportFileState.AsPublished => AsPublished,
        ReportFileState.ModifiedOutside => ModifiedOutside,
        ReportFileState.Missing => Missing,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "未知的報告檔案狀態。")
    };
}

/// <summary>
/// 產物可追溯到的資料庫結果參照。這裡只保存不含帳表內容的識別值，不保存公司、科目、傳票或檔案路徑。
/// 工作底稿的 FilterDataRevision 記下這次所選情境重算時的來源版本。缺少這個版本時一律當成過期，
/// 不能因為沒有版本就推定資料沒變。
/// </summary>
public sealed record ReportSourceRefs(
    string? ValidationResultId = null,
    string? PrescreenResultId = null,
    string? ScenarioRevision = null,
    IReadOnlyList<int>? ScenarioPositions = null,
    string? FilterDataRevision = null);

/// <summary>
/// 案件內一份報告的索引紀錄。<see cref="RelativeFileName"/> 一律只是案件資料夾底下第一層的檔名。
/// 絕對路徑由儲存服務依目前的案件目錄解析，只供本機畫面使用。需要實體檔案時改用 <see cref="IReportStore.ResolvePathAsync"/>。
/// <see cref="Bytes"/> 與 <see cref="LastWriteUtc"/> 是 JET 寫完檔案當下記下的值，只用來判斷
/// <see cref="FileState"/>，不拿來核對內容，也不會因此拒絕操作。
/// </summary>
public sealed record Report(
    string ReportId,
    ReportKind Kind,
    string RelativeFileName,
    ReportSourceRefs SourceRef,
    DateTimeOffset GeneratedUtc,
    long Bytes,
    DateTimeOffset? LastWriteUtc,
    bool Stale,
    ReportFileState FileState = ReportFileState.AsPublished)
{
    // 匯出時的版本和人員隨底稿保存在清單裡，開啟案件時不從目前的程式或帳號補值。
    internal WorkingPaperExport? WorkingPaperExport { get; init; }

    // 只供本機畫面使用。搬移案件後由 store 重新算出，不會寫進 manifest。
    [System.Text.Json.Serialization.JsonIgnore]
    public string? FullPath { get; init; }
}

/// <summary>把報告內容寫進 store 提供的暫存串流，writer 不能關閉這個串流。</summary>
public delegate Task ReportContentWriter(Stream output, CancellationToken cancellationToken);

/// <summary>
/// 單份報告的寫入要求。呼叫端不提供檔名或路徑，正式檔名與報告識別碼都由 store 產生。
/// </summary>
public sealed record ReportWriteRequest(
    ReportKind Kind,
    ReportSourceRefs SourceRef,
    ReportContentWriter WriteContentAsync,
    string? PeriodStart = null,
    string? PeriodEnd = null)
{
    internal string? WorkingPaperProjectCode { get; init; }
}

/// <summary>工作底稿發布時的資料。檔名與匯出時間由報告清單提供。</summary>
internal sealed record WorkingPaperExport(string AppVersion, string ProjectCode, string OperatorName);
