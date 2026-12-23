using System.Globalization;
using JET.Domain;

namespace JET.AuditCore;

internal sealed record AuditMutationEffects(
    bool InvalidateValidation,
    bool InvalidatePrescreen,
    bool InvalidateFilterHits,
    bool InvalidateFilterScenarioDefinitions,
    bool ClearGlControlTotal,
    bool ClearAccountMapping)
{
    internal static AuditMutationEffects For(AuditMutation mutation)
    {
        var impact = AuditDependencyPolicy.For(mutation);
        return new AuditMutationEffects(
            impact.InvalidateValidation,
            impact.InvalidatePrescreen,
            impact.InvalidateFilterHits,
            impact.InvalidateFilterScenarioDefinitions,
            impact.ClearGlControlTotal,
            impact.ClearAccountMapping);
    }
}

internal enum IntakeOperation
{
    Replace,
    Append
}

internal sealed record IntakeSourceRequest(
    string FilePath,
    bool FileExists,
    bool ReaderSupports);

internal sealed record IntakeRequest(
    string ActionName,
    string ProjectId,
    DatasetKind Kind,
    IReadOnlyList<IntakeSourceRequest> Sources,
    string Mode)
{
    // 只有一個來源檔時用的建構式，呼叫端不必自己組來源清單。
    internal IntakeRequest(
        string ActionName,
        string ProjectId,
        DatasetKind Kind,
        string FilePath,
        bool FileExists,
        bool ReaderSupports,
        string Mode)
        : this(
            ActionName,
            ProjectId,
            Kind,
            [new IntakeSourceRequest(FilePath, FileExists, ReaderSupports)],
            Mode)
    {
    }
}

internal sealed record IntakePlan(
    IntakeRequest Request,
    IntakeOperation Operation,
    AuditMutationEffects Effects);

internal sealed record IntakeFacts(ImportBatchResult Data);

internal sealed record IntakeResult(
    ImportBatchResult Data,
    AuditMutationEffects Effects);

internal interface IIntakeFactsPort
{
    Task<IntakeFacts> ExecuteAsync(
        IntakePlan plan,
        IReadOnlyList<ImportSourceInput> sources,
        CancellationToken cancellationToken);
}

internal sealed record GlMappingRequest(
    string ProjectId,
    string BatchId,
    IReadOnlyDictionary<string, string> Mapping,
    GlAmountMode AmountMode,
    IReadOnlyList<string> SourceColumns,
    int MoneyScale,
    DateParseOptions DateOptions,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    GlPostingStatusPolicy? PostingStatusPolicy,
    DateTimeOffset CommittedUtc)
{
    internal GlMappingOptions? ProjectionOptions { get; init; }

    internal GlMappingRequest(
        string projectId,
        string batchId,
        IReadOnlyDictionary<string, string> mapping,
        GlAmountMode amountMode,
        IReadOnlyList<string> sourceColumns,
        int moneyScale,
        DateParseOptions dateOptions)
        : this(
            projectId,
            batchId,
            mapping,
            amountMode,
            sourceColumns,
            moneyScale,
            dateOptions,
            DateOnly.MinValue,
            DateOnly.MaxValue,
            PostingStatusPolicy: null,
            CommittedUtc: DateTimeOffset.UnixEpoch)
    {
    }
}

internal sealed record GlExcludedPopulationPlan(
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    bool PostingStatusMapped,
    GlPostingStatusPolicy? PostingStatusPolicy);

internal sealed record GlMappingPlan(
    GlMappingRequest Request,
    GlMappingSpec Spec,
    GlExcludedPopulationPlan GlExcludedPopulationPlan,
    AuditMutationEffects Effects);

internal sealed record GlMappingResult(
    GlMappingSpec Spec,
    ProjectionResult Projection,
    AuditMutationEffects Effects);

internal sealed record TbMappingRequest(
    string ProjectId,
    string BatchId,
    IReadOnlyDictionary<string, string> Mapping,
    TbChangeMode ChangeMode,
    IReadOnlyList<string> SourceColumns,
    int MoneyScale,
    DateTimeOffset CommittedUtc);

internal sealed record TbMappingPlan(
    TbMappingRequest Request,
    TbMappingSpec Spec,
    AuditMutationEffects Effects);

internal sealed record TbMappingResult(
    TbMappingSpec Spec,
    ProjectionResult Projection,
    AuditMutationEffects Effects);

internal interface IMappingFactsPort
{
    Task<ProjectionResult> ExecuteAsync(
        GlMappingPlan plan,
        CancellationToken cancellationToken,
        Action<ProjectionProgress>? progress = null);

    Task<ProjectionResult> ExecuteAsync(
        TbMappingPlan plan,
        CancellationToken cancellationToken,
        Action<ProjectionProgress>? progress = null);
}

internal sealed record AccountMappingRequest(
    string ProjectId,
    string FilePath,
    bool FileExists,
    string Extension,
    string Mode);

internal sealed record AccountMappingPlan(
    AccountMappingRequest Request,
    AuditMutationEffects Effects);

internal sealed class AccountMappingProjection
{
    private const int MaxReportedErrors = 10;

    private readonly string _codeColumn;
    private readonly string _nameColumn;
    private readonly string _categoryColumn;
    private readonly bool _categoryColumnFoundByPosition;
    private readonly AccountCategorySnapshot _categorySnapshot;
    private readonly Dictionary<string, AccountMappingRow> _projected =
        new(StringComparer.Ordinal);
    // 匯入檔裡案件還沒有的分類名稱，依第一次出現的順序排列。同一個名稱不分大小寫，只保留第一次出現的寫法。
    private readonly Dictionary<string, AccountCategory> _newCategories =
        new(StringComparer.OrdinalIgnoreCase);
    // 前幾列的錯誤。UnknownCategory 標出照欄位順序認出分類欄、分類又不存在的列，怎麼改的那一句由 ListErrors 決定放在哪裡。
    private readonly List<(string Text, bool UnknownCategory)> _firstErrors = [];
    private int _errorCount;

    // 照欄位順序認出分類欄、分類又不存在時，告訴使用者怎麼改的那一句。
    private static readonly string UnknownCategoryNextStep =
        $"請改用現有分類，或把欄名改成「{AccountMappingColumnMatcher.CategoryColumnName}」";

    /// <summary>匯入前案件的科目分類，新增的分類會接在這份清單後面。</summary>
    internal AccountCategorySnapshot CategorySnapshot => _categorySnapshot;

    /// <summary>
    /// 這次匯入要新增到案件的自訂分類，<see cref="Complete"/> 成功後才有內容。
    /// 只留匯入後還有科目使用的分類，排序接在案件既有分類的最後。
    /// </summary>
    internal IReadOnlyList<AccountCategory> AddedCategories { get; private set; } = [];

    internal AccountMappingProjection(
        IReadOnlyList<string> columns,
        AccountCategorySnapshot categorySnapshot)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(categorySnapshot);
        AccountCategoryInvariant.ValidateReplacement(categorySnapshot.Categories);
        this._categorySnapshot = categorySnapshot;
        var resolved = AccountMappingColumnMatcher.ResolveDetailed(columns);
        _codeColumn = resolved.Code.Column;
        _nameColumn = resolved.Name.Column;
        _categoryColumn = resolved.Category.Column;
        _categoryColumnFoundByPosition = resolved.Category.Method == AccountMappingColumnResolver.MatchMethod.Position;
    }

    internal void Observe(StagingRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        row.Values.TryGetValue(_codeColumn, out var rawCode);
        var code = rawCode?.Trim();
        if (string.IsNullOrEmpty(code))
        {
            AddError($"第 {row.SourceRowNumber} 列：科目編號空白");
            return;
        }

        row.Values.TryGetValue(_categoryColumn, out var rawCategory);
        if (!TryResolveCategory(rawCategory, out var category, out var categoryError, out var unknownCategory))
        {
            AddError($"第 {row.SourceRowNumber} 列：{categoryError}", unknownCategory);
            return;
        }

        row.Values.TryGetValue(_nameColumn, out var rawName);
        var name = string.IsNullOrWhiteSpace(rawName) ? null : rawName.Trim();
        // 科目配對範本與工作底稿的科目配對工作表，會在沒有名稱可寫的科目填上「Not in TB」，讀到這個值時當成科目沒有名稱。
        if (string.Equals(name, AccountMappingExportRow.NotInTbName, StringComparison.Ordinal))
        {
            name = null;
        }

        // 長度上限沿用 TextStorageLimits 的共用值。文字超過上限時不會自動截短，這一列會記成錯誤，整批匯入都不儲存。
        if (code.Length > TextStorageLimits.KeyUtf16CodeUnits)
        {
            AddError($"第 {row.SourceRowNumber} 列：科目編號超過 {TextStorageLimits.KeyUtf16CodeUnits} 個字");
            return;
        }

        if (name?.Length > TextStorageLimits.TextUtf16CodeUnits)
        {
            AddError($"第 {row.SourceRowNumber} 列：科目名稱超過 {TextStorageLimits.TextUtf16CodeUnits} 個字");
            return;
        }

        // 同一個科目代號重複出現時，後面的列會蓋掉前面的列，但它在 Dictionary 裡的位置仍維持第一次出現時的順序。
        _projected[code] = new AccountMappingRow(
            row.SourceRowNumber,
            code,
            name,
            category.Label,
            category.CategoryId,
            AccountCategoryCatalog.LegacyLabelForSemanticRole(category.SemanticRole))
        {
            HasExplicitCategory = !string.IsNullOrWhiteSpace(rawCategory)
        };
    }

    internal IReadOnlyList<AccountMappingRow> Complete(
        int rowCount,
        string fileName)
    {
        if (rowCount == 0)
        {
            throw new JetActionException(
                JetErrorCodes.EmptyWorkbook,
                $"檔案「{fileName}」沒有任何資料列。");
        }

        if (_errorCount > 0)
        {
            throw new JetActionException(
                JetErrorCodes.ProjectionFailed,
                $"科目配對範本有 {CountText.Format(_errorCount)} 列無法讀取，本次未匯入：{ListErrors()}");
        }

        var rows = _projected.Values.ToArray();
        // 同一個科目重複出現時，後面的列會蓋掉前面的列。新分類如果只出現在被蓋掉的列，就沒有科目使用，所以不加進案件。
        var used = rows.Select(row => row.CategoryId).ToHashSet(StringComparer.Ordinal);
        var nextOrdinal = _categorySnapshot.Categories.Max(item => item.Ordinal) + 1;
        AddedCategories = _newCategories.Values
            .Where(category => used.Contains(category.CategoryId))
            .Select((category, index) => category with { Ordinal = nextOrdinal + index })
            .ToArray();
        return rows;
    }

    /// <summary>
    /// 分類欄的每一格先比對案件已有的分類。比對不到的名稱當成新的自訂分類，做法和舊版範本可以自行新增分類一樣。
    /// </summary>
    private bool TryResolveCategory(string? raw, out AccountCategory category, out string error, out bool unknownCategory)
    {
        error = string.Empty;
        unknownCategory = false;
        if (AccountCategoryCatalog.TryResolveImportCategory(_categorySnapshot, raw, out category))
        {
            return true;
        }

        var label = raw!.Trim();
        if (_newCategories.TryGetValue(label, out category!))
        {
            return true;
        }

        // 分類欄是照欄位順序認出來的時候，選到的可能不是科目配對的檔案或工作表，所以這時不把那一欄的內容當成新分類，而是回報錯誤。
        if (_categoryColumnFoundByPosition)
        {
            error = $"分類「{label}」不存在";
            unknownCategory = true;
            return false;
        }

        if (label.Length > AccountCategoryInvariant.MaxLabelLength)
        {
            error = $"分類名稱超過 {AccountCategoryInvariant.MaxLabelLength} 個字";
            return false;
        }

        // 做法和在分類設定新增分類一樣，新分類沒有上層，也不參與收入、現金等借貸組合檢查。排序要等匯入完成時才決定。
        category = new AccountCategory(
            AccountCategoryInvariant.NewCustomId(),
            label,
            0,
            AccountCategoryBuiltIns.OthersRole,
            false);
        _newCategories.Add(label, category);
        return true;
    }

    private void AddError(string message, bool unknownCategory = false)
    {
        _errorCount++;
        if (_firstErrors.Count < MaxReportedErrors)
        {
            _firstErrors.Add((message, unknownCategory));
        }
    }

    /// <summary>
    /// 用「、」列出前幾列的錯誤。只有一列是分類不存在時，那一列的句子直接接著寫怎麼改。
    /// 好幾列都是分類不存在時，每列只寫哪個分類不存在，怎麼改在最後寫一次，同一句不重複出現。
    /// </summary>
    private string ListErrors()
    {
        var unknownCategoryCount = _firstErrors.Count(error => error.UnknownCategory);
        var listed = string.Join("、", _firstErrors.Select(error =>
            error.UnknownCategory && unknownCategoryCount == 1
                ? $"{error.Text}，{UnknownCategoryNextStep}"
                : error.Text));
        return unknownCategoryCount > 1 ? $"{listed}。{UnknownCategoryNextStep}" : listed;
    }

}

internal sealed record AccountMappingFacts(
    AccountMappingImportResult Import,
    AccountMappingState State);

internal sealed record AccountMappingResult(
    AccountMappingImportResult Import,
    AccountMappingState State,
    AuditMutationEffects Effects)
{
    internal string? ColumnMappingWarning
    {
        get
        {
            var columns = AccountMappingColumnMatcher.ResolveDetailed(Import.Columns);
            var positional = new[] { (columns.Code, "科目編號"), (columns.Name, "科目名稱"), (columns.Category, "科目分類") }
                .Where(item => item.Item1.Method == AccountMappingColumnResolver.MatchMethod.Position)
                .Select(item => $"「{item.Item1.Column}」為{item.Item2}").ToArray();
            return positional.Length == 0 ? null : "部分欄名無法辨識，已依欄位順序對應：" + string.Join("、", positional) + "。";
        }
    }
}

internal sealed record AuthorizedPreparerRequest(
    string ProjectId,
    string FilePath,
    bool FileExists,
    string Extension,
    string Mode,
    string? SourceColumn = null);

internal sealed record AuthorizedPreparerPlan(
    AuthorizedPreparerRequest Request,
    AuditMutationEffects Effects);

internal sealed class AuthorizedPreparerProjection
{
    private const int MaxReportedErrors = 10;

    private readonly IReadOnlyList<string> _columns;
    private readonly List<string> _firstErrors = [];
    private int _errorCount;
    private readonly string? _requestedColumn;
    // 人員識別值去掉頭尾空白後，不分大小寫刪除重複的值，規則和 GL 建立人員的比對相同。重複時保留第一次出現的寫法。
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private string? _nameColumn;
    private bool _isResolved;

    internal int BlankRowCount { get; private set; }
    internal int DuplicateRowCount { get; private set; }
    internal string SourceColumn { get { ResolveColumns(); return _nameColumn!; } }

    internal AuthorizedPreparerProjection(IReadOnlyList<string> columns, string? sourceColumn = null)
    {
        ArgumentNullException.ThrowIfNull(columns);
        this._columns = columns;
        _requestedColumn = sourceColumn;
    }

    internal void ResolveColumns()
    {
        if (_isResolved)
        {
            return;
        }

        _nameColumn = AuthorizedPreparerColumnResolver.Resolve(_columns, _requestedColumn);
        _isResolved = true;
    }

    internal void Observe(StagingRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        ResolveColumns();
        if (!row.Values.TryGetValue(_nameColumn!, out var rawName))
        {
            BlankRowCount++;
            return;
        }

        var name = rawName?.Trim();
        if (name?.Length > TextStorageLimits.KeyUtf16CodeUnits)
        {
            // 長度上限沿用 TextStorageLimits 的共用值。文字超過上限時不會自動截短，這一列會記成錯誤，整批匯入都不儲存。
            _errorCount++;
            if (_firstErrors.Count < MaxReportedErrors)
            {
                _firstErrors.Add(
                    $"第 {row.SourceRowNumber} 列：人員識別值超過 {TextStorageLimits.KeyUtf16CodeUnits} 個字");
            }

            return;
        }

        if (!string.IsNullOrEmpty(name))
        {
            if (!_names.Add(name)) DuplicateRowCount++;
        }
        else BlankRowCount++;
    }

    internal IReadOnlyList<string> Complete(int rowCount, string fileName)
    {
        ResolveColumns();
        if (rowCount == 0)
        {
            throw new JetActionException(
                JetErrorCodes.EmptyWorkbook,
                $"檔案「{fileName}」沒有任何資料列。");
        }

        if (_errorCount > 0)
        {
            throw new JetActionException(
                JetErrorCodes.ProjectionFailed,
                $"授權編製人員清單有 {CountText.Format(_errorCount)} 列無法讀取，本次未匯入：{string.Join("、", _firstErrors)}");
        }

        if (_names.Count == 0)
            throw new JetActionException(JetErrorCodes.InvalidPayload,
                "選取的人員識別欄沒有任何有效識別值，請改選其他識別欄或換檔。", field: "sourceColumn");
        return _names.ToArray();
    }

}

internal sealed record AuthorizedPreparerFacts(AuthorizedPreparerImportResult Import);

internal sealed record AuthorizedPreparerResult(
    AuthorizedPreparerImportResult Import,
    AuditMutationEffects Effects);

internal sealed record CalendarInlineRequest(
    string ActionName,
    string ProjectId,
    CalendarDayType DayType,
    IReadOnlyList<string> Dates);

internal sealed record CalendarFileRequest(
    string ActionName,
    string ProjectId,
    CalendarDayType DayType,
    string FilePath,
    bool FileExists,
    string Extension)
{
    /// <summary>案件的日期讀法，決定民國年的寫法算不算日期。沒有帶時用預設值。</summary>
    public DateParseOptions DateOptions { get; init; } = DateParseOptions.Default;
}

internal sealed record CalendarPlan(
    string ActionName,
    string ProjectId,
    CalendarDayType DayType,
    IReadOnlyList<string>? Dates,
    AuditMutationEffects Effects)
{
    /// <summary>讀清單檔的日期欄時用的日期讀法，和這個案件讀 GL 日期時相同。</summary>
    public DateParseOptions DateOptions { get; init; } = DateParseOptions.Default;
}

internal sealed record CalendarFacts(int Count);

internal sealed record CalendarResult(
    int Count,
    AuditMutationEffects Effects);

internal sealed record NonWorkingDaysRequest(
    string ProjectId,
    IReadOnlyList<int>? CurrentDays,
    NonWorkingDaysSelection Requested);

internal sealed record NonWorkingDaysSelection(IReadOnlyList<int> NormalizedDays);

internal sealed record NonWorkingDaysPlan(
    string ProjectId,
    IReadOnlyList<int> NormalizedDays,
    bool ShouldExecute,
    AuditMutationEffects Effects);

internal sealed record NonWorkingDaysResult(
    IReadOnlyList<int> NormalizedDays,
    AuditMutationEffects Effects);

internal interface IReferenceDataFactsPort
{
    Task<AccountMappingFacts> ExecuteAsync(
        AccountMappingPlan plan,
        ImportSourceDescriptor source,
        IReadOnlyList<string> columns,
        AccountMappingProjection projection,
        IAsyncEnumerable<StagingRow> rows,
        CancellationToken cancellationToken);

    Task<AuthorizedPreparerFacts> ExecuteAsync(
        AuthorizedPreparerPlan plan,
        ImportSourceDescriptor source,
        IReadOnlyList<string> columns,
        AuthorizedPreparerProjection projection,
        IAsyncEnumerable<StagingRow> rows,
        CancellationToken cancellationToken);

    Task<CalendarFacts> ExecuteAsync(
        CalendarPlan plan,
        IReadOnlyList<CalendarDayEntry> entries,
        CancellationToken cancellationToken);

    /// <summary>
    /// 清除依休息日算出的結果並記下新的休息日。提交前會先執行 <paramref name="saveSettings"/> 寫入設定檔，
    /// 如果它失敗，整筆變更都會回復。
    /// </summary>
    Task ExecuteAsync(
        NonWorkingDaysPlan plan,
        Func<CancellationToken, Task> saveSettings,
        CancellationToken cancellationToken);
}

internal interface IAccountMappingImportPersistence
{
    Task<AccountMappingImportResult> ImportAsync(
        string projectId,
        ImportSourceDescriptor source,
        IReadOnlyList<string> columns,
        AccountMappingProjection projection,
        IAsyncEnumerable<StagingRow> rows,
        CancellationToken cancellationToken);

    Task<AccountMappingState?> FindStateAsync(
        string projectId,
        CancellationToken cancellationToken);
}

internal interface IAuthorizedPreparerImportPersistence
{
    Task<AuthorizedPreparerImportResult> ImportAsync(
        string projectId,
        ImportSourceDescriptor source,
        IReadOnlyList<string> columns,
        AuthorizedPreparerProjection projection,
        IAsyncEnumerable<StagingRow> rows,
        CancellationToken cancellationToken);
}

internal sealed record ProjectCreateRequest(
    ProjectDocument Document,
    bool HasUserSuppliedProjectName,
    string Principal);

internal sealed record ProjectCreatePlan(
    ProjectDocument Document,
    bool HasUserSuppliedProjectName,
    string Principal);

internal sealed record ProjectCreateFacts(
    ProjectDocument Document,
    string Principal,
    bool LockAcquiredThisCall,
    IProjectCreateBackendAttempt BackendAttempt);

internal sealed record ProjectCreateResult(ProjectDocument Document);

internal interface IProjectCreateBackendAttempt
{
    Task PrepareAsync(CancellationToken cancellationToken);

    Task CommitAsync(CancellationToken cancellationToken);

    Task RollbackAsync(CancellationToken cancellationToken);
}

internal sealed class ProjectCreateLockHeldException(
    string lockedBy,
    string machineName,
    DateTimeOffset lockedUtc) : Exception
{
    internal string LockedBy { get; } = lockedBy;
    internal string MachineName { get; } = machineName;
    internal DateTimeOffset LockedUtc { get; } = lockedUtc;
}

internal sealed class ProjectCreateExistingWorkLockException : Exception;

internal interface IProjectCreateFactsPort
{
    Task<ProjectCreateFacts> ExecuteAsync(
        ProjectCreatePlan plan,
        CancellationToken cancellationToken);

    Task CompleteAsync(
        ProjectCreateFacts facts,
        CancellationToken cancellationToken);

    Task RollbackAsync(
        ProjectCreateFacts facts,
        CancellationToken cancellationToken);
}

internal interface IProjectCreateBackendPort
{
    Task PrepareAsync(
        ProjectDocument document,
        CancellationToken cancellationToken);

    Task<IProjectCreateBackendAttempt> BeginAsync(
        ProjectDocument document,
        string principal,
        CancellationToken cancellationToken);
}

/// <summary>案件建立、資料匯入、欄位配對與參考資料這幾類動作的規劃與結果判定。</summary>
public static partial class JetAuditProgram
{
    internal static IntakePlan Plan(IntakeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operation = request.Mode.Equals("append", StringComparison.OrdinalIgnoreCase)
            ? IntakeOperation.Append
            : request.Mode.Equals("replace", StringComparison.OrdinalIgnoreCase)
                ? IntakeOperation.Replace
                : throw JetPayloadRejection.Create(JetErrorCodes.UnsupportedMode, "import_mode_invalid");

        if (request.Sources is null || request.Sources.Count == 0)
        {
            throw new JetActionException(
                JetErrorCodes.InvalidPayload,
                "匯入來源清單不得為空。");
        }

        foreach (var source in request.Sources)
        {
            if (!source.FileExists)
            {
                throw new JetActionException(
                    JetErrorCodes.FileNotFound,
                    $"找不到檔案「{Path.GetFileName(source.FilePath)}」。");
            }

            if (!source.ReaderSupports)
            {
                throw new JetActionException(
                    JetErrorCodes.UnsupportedFileType,
                    $"不支援檔案「{Path.GetFileName(source.FilePath)}」的類型「{ExtensionOf(source.FilePath)}」，支援 .xlsx、.xlsm、.xls、.csv、.txt，以及 Access .mdb、.accdb。");
            }
        }

        var expectedAction = request.Kind == DatasetKind.Gl
            ? "import.gl.fromFile"
            : "import.tb.fromFile";
        if (!string.Equals(request.ActionName, expectedAction, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Dataset '{request.Kind}' 不得由 action '{request.ActionName}' 執行。");
        }

        var mutation = request.Kind == DatasetKind.Gl
            ? AuditMutation.GlImport
            : AuditMutation.TbImport;
        return new IntakePlan(
            request,
            operation,
            AuditMutationEffects.For(mutation));
    }

    internal static IntakeResult Finalize(IntakePlan plan, IntakeFacts facts)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(facts);
        return new IntakeResult(facts.Data, plan.Effects);
    }

    internal static GlAmountMode ParseGlAmountMode(string amountModeName)
    {
        if (GlAmountModeNames.TryParse(amountModeName, out var amountMode))
        {
            return amountMode;
        }

        // 允許值：signed、side、flag、dual。畫面送不出其他值，出現時只會是程式送錯資料或存檔損毀，使用者在畫面上無從修正，所以只記檢查代號。
        throw JetPayloadRejection.Create(JetErrorCodes.UnsupportedMode, "amount_mode_unknown");
    }

    internal static TbChangeMode ParseTbChangeMode(string changeModeName)
    {
        if (TbChangeModeNames.TryParse(changeModeName, out var changeMode))
        {
            return changeMode;
        }

        // 允許值：direct、debitCredit、openClose、openCloseBySide。畫面送不出其他值，出現時只會是程式送錯資料或存檔損毀，使用者在畫面上無從修正，所以只記檢查代號。
        throw JetPayloadRejection.Create(JetErrorCodes.UnsupportedMode, "change_mode_unknown");
    }

    internal static GlMappingPlan Plan(GlMappingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var baseSpec = new GlMappingSpec(request.Mapping, request.AmountMode);
        var validation = MappingValidator.ValidateGl(baseSpec, request.SourceColumns);
        if (validation.MissingRequiredKeys.Any(key => key is GlMappingKeys.DrCrDebitCode or GlMappingKeys.DrCrCreditCode))
        {
            throw new JetActionException(JetErrorCodes.MissingRequiredMapping,
                "借方代碼或貸方代碼至少填寫一個。",
                field: validation.MissingRequiredKeys.Contains(GlMappingKeys.DrCrCreditCode)
                    ? GlMappingKeys.DrCrCreditCode : GlMappingKeys.DrCrDebitCode);
        }
        EnsureMappingValid(validation, JetFieldCatalog.GlMappingSlots);
        if (request.AmountMode is GlAmountMode.AmountWithSide or GlAmountMode.AmountWithFlag
            && request.Mapping.TryGetValue(GlMappingKeys.DrCrDebitCode, out var debitCode) && !string.IsNullOrWhiteSpace(debitCode)
            && request.Mapping.TryGetValue(GlMappingKeys.DrCrCreditCode, out var creditCode) && !string.IsNullOrWhiteSpace(creditCode)
            && string.Equals(debitCode.Trim(), creditCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new JetActionException(JetErrorCodes.InvalidPayload,
                "借方與貸方代碼必須不同。",
                field: GlMappingKeys.DrCrCreditCode);
        }
        var postingStatusMapped = request.Mapping.TryGetValue(
                GlMappingKeys.PostingStatus,
                out var postingStatusColumn)
            && !string.IsNullOrWhiteSpace(postingStatusColumn);
        GlPostingStatusPolicy? postingStatusPolicy;
        try
        {
            postingStatusPolicy = GlExcludedPopulation.NormalizePolicy(
                postingStatusMapped,
                request.PostingStatusPolicy);
        }
        catch (ArgumentException exception)
        {
            throw new JetActionException(
                JetErrorCodes.InvalidPayload,
                "過帳狀態欄位與要納入的值不一致，請重新選擇。",
                innerException: exception);
        }

        GlMappingOptions options;
        try
        {
            options = GlMappingOptionsRules.NormalizeAndValidate(
                request.Mapping,
                request.SourceColumns,
                (request.ProjectionOptions ?? GlMappingOptions.NormalizeLegacy(request.Mapping)) with
                {
                    PostingStatusPolicy = postingStatusPolicy
                });
        }
        catch (ArgumentException exception) when (exception.Data[ManualAutoPolicyErrors.OverlapValueKey] is string)
        {
            var overlap = (string)exception.Data[ManualAutoPolicyErrors.OverlapValueKey]!;
            var message = $"「{overlap}」同時列在人工和自動，請只留在其中一邊。";
            throw new JetActionException(JetErrorCodes.InvalidPayload, message, innerException: exception)
            {
                Details = [new JetErrorDetail(null, null, message)
                {
                    SourceColumn = request.Mapping.GetValueOrDefault(GlMappingKeys.IsManual),
                    ReasonCode = ProjectionErrorCodes.ManualOverlap
                }]
            };
        }
        catch (ArgumentException exception)
        {
            throw new JetActionException(
                JetErrorCodes.InvalidPayload,
                "傳票核准日、人工與自動分錄、攸關資料元素欄位或往下填補空白的欄位設定互相衝突，請檢查這幾項。",
                innerException: exception);
        }

        var spec = baseSpec with { Options = options };

        return new GlMappingPlan(
            request,
            spec,
            new GlExcludedPopulationPlan(
                request.PeriodStart,
                request.PeriodEnd,
                postingStatusMapped,
                postingStatusPolicy),
            AuditMutationEffects.For(AuditMutation.GlProjection));
    }

    internal static TbMappingPlan Plan(TbMappingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var spec = new TbMappingSpec(request.Mapping, request.ChangeMode);
        EnsureMappingValid(MappingValidator.ValidateTb(spec, request.SourceColumns), JetFieldCatalog.TbMappingSlots);
        return new TbMappingPlan(
            request,
            spec,
            AuditMutationEffects.For(AuditMutation.TbProjection));
    }

    internal static GlMappingResult Finalize(
        GlMappingPlan plan,
        ProjectionResult projection)
    {
        ArgumentNullException.ThrowIfNull(plan);
        EnsureProjected(projection);
        return new GlMappingResult(plan.Spec, projection, plan.Effects);
    }

    internal static TbMappingResult Finalize(
        TbMappingPlan plan,
        ProjectionResult projection)
    {
        ArgumentNullException.ThrowIfNull(plan);
        EnsureProjected(projection);
        return new TbMappingResult(plan.Spec, projection, plan.Effects);
    }

    internal static AccountMappingPlan Plan(AccountMappingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireReplaceOnly(request.Mode, "account_mapping_mode_not_replace");
        RequireFile(request.FilePath, request.FileExists);
        if (request.Extension is not (".xlsx" or ".csv"))
        {
            throw new JetActionException(
                JetErrorCodes.UnsupportedFileType,
                $"不支援的檔案類型「{request.Extension}」，科目配對範本支援 .xlsx、.csv。");
        }

        return new AccountMappingPlan(
            request,
            AuditMutationEffects.For(AuditMutation.AccountMapping));
    }

    internal static AccountMappingProjection PrepareAccountMappingProjection(
        IReadOnlyList<string> columns) =>
        new(columns, AccountCategoryCatalog.BuiltInSnapshot);

    internal static AccountMappingProjection PrepareAccountMappingProjection(
        IReadOnlyList<string> columns,
        AccountCategorySnapshot categorySnapshot) =>
        new(columns, categorySnapshot);

    internal static AuthorizedPreparerPlan Plan(AuthorizedPreparerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireReplaceOnly(request.Mode, "authorized_preparer_mode_not_replace");
        RequireFile(request.FilePath, request.FileExists);
        if (request.Extension != ".xlsx")
        {
            throw new JetActionException(
                JetErrorCodes.UnsupportedFileType,
                $"不支援的檔案類型「{request.Extension}」，授權編製人員清單僅支援 .xlsx。");
        }

        return new AuthorizedPreparerPlan(
            request,
            AuditMutationEffects.For(AuditMutation.AuthorizedPreparer));
    }

    internal static AuthorizedPreparerProjection PrepareAuthorizedPreparerProjection(
        IReadOnlyList<string> columns, string? sourceColumn = null) =>
        new(columns, sourceColumn);

    internal static CalendarPlan Plan(CalendarInlineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalized = new List<string>(request.Dates.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var date in request.Dates)
        {
            if (!DateTime.TryParseExact(
                    date,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out _))
            {
                throw JetPayloadRejection.Create(JetErrorCodes.InvalidPayload, "calendar_date_invalid");
            }

            if (seen.Add(date))
            {
                normalized.Add(date);
            }
        }

        return CalendarPlanFor(
            request.ActionName,
            request.ProjectId,
            request.DayType,
            normalized);
    }

    /// <summary>兩份清單在畫面上的名稱。</summary>
    private static string CalendarListName(CalendarDayType dayType) =>
        dayType == CalendarDayType.Holiday ? "國定假日清單" : "補班日清單";

    internal static CalendarPlan Plan(CalendarFileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireFile(request.FilePath, request.FileExists);
        if (request.Extension != ".xlsx")
        {
            throw new JetActionException(
                JetErrorCodes.UnsupportedFileType,
                $"不支援的檔案類型「{request.Extension}」，{CalendarListName(request.DayType)}僅支援 .xlsx。");
        }

        return CalendarPlanFor(
            request.ActionName,
            request.ProjectId,
            request.DayType,
            dates: null) with
        {
            DateOptions = request.DateOptions
        };
    }

    internal static NonWorkingDaysPlan Plan(NonWorkingDaysRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Requested);
        var normalized = request.Requested.NormalizedDays;
        var current = NonWorkingDays.Resolve(request.CurrentDays);
        return new NonWorkingDaysPlan(
            request.ProjectId,
            normalized,
            ShouldExecute: !current.SequenceEqual(normalized),
            AuditMutationEffects.For(AuditMutation.Calendar));
    }

    internal static NonWorkingDaysSelection ValidateNonWorkingDays(
        IReadOnlyList<int> requestedDays) =>
        new(NonWorkingDays.Validate(requestedDays));

    internal static async Task<IReadOnlyList<CalendarDayEntry>> ProjectCalendarFileAsync(
        CalendarPlan plan,
        IReadOnlyList<string> columns,
        IAsyncEnumerable<StagingRow> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);

        var (dateKey, nameKey, flagKey) = plan.DayType == CalendarDayType.Holiday
            ? (
                CalendarImportColumns.HolidayDate,
                CalendarImportColumns.HolidayName,
                (string?)CalendarImportColumns.HolidayFlag)
            : (
                CalendarImportColumns.MakeupDate,
                CalendarImportColumns.MakeupDesc,
                null);
        var dateColumn = FindColumn(columns, dateKey)
            ?? throw new JetActionException(
                JetErrorCodes.ProjectionFailed,
                $"檔案第 2 列沒有 {dateKey} 欄，請把欄名放在第 2 列。");
        var nameColumn = FindColumn(columns, nameKey);
        var flagColumn = flagKey is null ? null : FindColumn(columns, flagKey);

        var collected = new List<CalendarDayEntry>();
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            row.Values.TryGetValue(dateColumn, out var rawDate);
            var date = rawDate?.Trim();
            if (string.IsNullOrEmpty(date))
            {
                errors.Add($"第 {row.SourceRowNumber} 列：日期空白");
                continue;
            }

            // 清單的日期和 GL 的日期用同一種讀法，使用者不必為這兩份清單另外記一套寫法。
            // Excel 的日期儲存格在讀檔時已經換成年月日的文字。讀不成日期的值一樣會讓整份清單不儲存。
            if (!DateNormalizer.TryNormalize(date, plan.DateOptions, out var isoDate) || isoDate is null)
            {
                errors.Add(
                    $"第 {row.SourceRowNumber} 列：日期「{date}」不是 2026-12-31 這種格式");
                continue;
            }

            if (plan.DayType == CalendarDayType.Holiday && flagColumn is not null)
            {
                row.Values.TryGetValue(flagColumn, out var rawFlag);
                if (!string.Equals(
                        rawFlag?.Trim(),
                        "Y",
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            string? name = null;
            if (nameColumn is not null)
            {
                row.Values.TryGetValue(nameColumn, out var rawName);
                name = string.IsNullOrWhiteSpace(rawName) ? null : rawName.Trim();
            }

            // 長度上限沿用 TextStorageLimits 的共用值。文字超過上限時不會自動截短，這一列會記成錯誤，整份清單都不儲存。
            if (name?.Length > TextStorageLimits.CalendarDayNameUtf16CodeUnits)
            {
                errors.Add(
                    $"第 {row.SourceRowNumber} 列：「{nameColumn}」超過 {TextStorageLimits.CalendarDayNameUtf16CodeUnits} 個字");
                continue;
            }

            if (seen.Add(isoDate))
            {
                collected.Add(new CalendarDayEntry(isoDate, name));
            }
        }

        if (errors.Count > 0)
        {
            var detail = string.Join("、", errors.Take(10));
            throw new JetActionException(
                JetErrorCodes.ProjectionFailed,
                $"檔案有 {CountText.Format(errors.Count)} 列無法讀取：{detail}");
        }

        return collected;
    }

    internal static AccountMappingResult Finalize(
        AccountMappingPlan plan,
        AccountMappingFacts facts) =>
        new(facts.Import, facts.State, plan.Effects);

    internal static AuthorizedPreparerResult Finalize(
        AuthorizedPreparerPlan plan,
        AuthorizedPreparerFacts facts) =>
        new(facts.Import, plan.Effects);

    internal static CalendarResult Finalize(
        CalendarPlan plan,
        CalendarFacts facts) =>
        new(facts.Count, plan.Effects);

    internal static NonWorkingDaysResult Finalize(NonWorkingDaysPlan plan) =>
        new(plan.NormalizedDays, plan.Effects);

    internal static ProjectCreatePlan Plan(ProjectCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Document);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Principal);
        return new ProjectCreatePlan(
            request.Document,
            request.HasUserSuppliedProjectName,
            request.Principal);
    }

    internal static ProjectCreateResult Finalize(
        ProjectCreatePlan plan,
        ProjectCreateFacts facts)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(facts);
        if (!string.Equals(
                plan.Document.ProjectId,
                facts.Document.ProjectId,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("project.create facts 回傳了不同案件。");
        }

        return new ProjectCreateResult(facts.Document);
    }

    // 錯誤訊息列出缺少的必填欄時，用的是畫面上的欄位名稱，程式代號不會出現在訊息裡。
    private static void EnsureMappingValid(MappingValidationResult validation, IReadOnlyList<JetMappingSlot> slots)
    {
        if (validation.MissingRequiredKeys.Count > 0)
        {
            var labels = validation.MissingRequiredKeys.Select(key => JetFieldCatalog.MappingSlotLabel(slots, key));
            throw new JetActionException(
                JetErrorCodes.MissingRequiredMapping,
                $"尚有必填欄位未選擇來源欄：{string.Join("、", labels)}。");
        }

        if (validation.UnknownColumns.Count > 0)
        {
            throw new JetActionException(
                JetErrorCodes.MappingColumnNotFound,
                $"所選來源欄已不在本次匯入的資料中：{string.Join("、", validation.UnknownColumns)}，請重新選擇。");
        }
    }

    private static void EnsureProjected(ProjectionResult projection)
    {
        ArgumentNullException.ThrowIfNull(projection);
        if (projection.TotalErrorCount == 0)
        {
            return;
        }

        throw ProjectionFailureText.Create(projection);
    }

    private static CalendarPlan CalendarPlanFor(
        string actionName,
        string projectId,
        CalendarDayType dayType,
        IReadOnlyList<string>? dates)
    {
        var validAction = dayType switch
        {
            CalendarDayType.Holiday => actionName is "import.holiday" or "import.holiday.fromFile",
            CalendarDayType.Makeup => actionName is "import.makeupDay" or "import.makeupDay.fromFile",
            _ => false
        };
        if (!validAction)
        {
            throw new InvalidOperationException(
                $"Calendar type '{dayType}' 不得由 action '{actionName}' 執行。");
        }

        return new CalendarPlan(
            actionName,
            projectId,
            dayType,
            dates,
            AuditMutationEffects.For(AuditMutation.Calendar));
    }

    // 畫面只會送 replace，其他值只有在程式送錯資料時才會出現。
    private static void RequireReplaceOnly(
        string mode,
        string check)
    {
        if (!mode.Equals("replace", StringComparison.OrdinalIgnoreCase))
        {
            throw JetPayloadRejection.Create(JetErrorCodes.UnsupportedMode, check);
        }
    }

    private static void RequireFile(string filePath, bool exists)
    {
        if (!exists)
        {
            throw new JetActionException(
                JetErrorCodes.FileNotFound,
                $"找不到檔案「{Path.GetFileName(filePath)}」。");
        }
    }

    private static string ExtensionOf(string filePath) => Path.GetExtension(filePath);

    /// <summary>
    /// 在清單檔的欄名裡找指定的欄。只要欄名包含關鍵字就算找到，比對時不分大小寫，也忽略欄名裡的空白、底線與連字號，
    /// 所以 Date_of_Holiday、date of holiday 與 DateOfHoliday 都認得。
    /// </summary>
    private static string? FindColumn(
        IReadOnlyList<string> columns,
        string keyword)
    {
        var wanted = WithoutSeparators(keyword);
        foreach (var column in columns)
        {
            if (WithoutSeparators(column).Contains(wanted, StringComparison.OrdinalIgnoreCase))
            {
                return column;
            }
        }

        return null;
    }

    private static string WithoutSeparators(string columnName) =>
        string.Concat(columnName.Where(static character =>
            !char.IsWhiteSpace(character) && character is not ('_' or '-')));
}
