using System.Text.Json;
using JET.AuditCore;
using JET.Domain;
using Microsoft.Extensions.Logging;

namespace JET.Application;

/// <summary>
/// import.accountMapping.fromFile：匯入科目配對檔。
/// 格式固定三欄：科目代號、科目名稱、標準化分類。匯入時直接轉成正式資料，不必另外確認配對。
/// 匯入暫存表 pbc_account_mapping 與正式資料表 account_mapping 由 store 在同一個交易裡寫入。
/// 科目配對是整份替換的設定檔，只能整份取代。mode 不是 replace 就回 unsupported_mode。
/// </summary>
public sealed partial class ImportAccountMappingFromFileHandler : IApplicationActionHandler
{
    private readonly ITabularFileReader _reader;
    private readonly ProjectSession _session;
    private readonly ILogger? _logger;

    internal ImportAccountMappingFromFileHandler(
        ITabularFileReader reader,
        ProjectSession session, ILogger? logger = null)
    {
        this._reader = reader;
        this._session = session;
        this._logger = logger;
    }

    public string Action => "import.accountMapping.fromFile";

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = _session.RequireActive();
        var categorySnapshot = await repositories.AccountCategories.ReadAsync(projectId, cancellationToken);

        var filePath = PayloadReader.GetRequiredString(payload, "filePath");
        var fileName = ImportSourceFileName.Resolve(
            filePath,
            PayloadReader.GetOptionalString(payload, "fileName"));

        var mode = PayloadReader.GetOptionalString(payload, "mode") ?? "replace";
        var extension = Path.GetExtension(filePath).ToLowerInvariant();
        var plan = JetAuditProgram.Plan(
            new AccountMappingRequest(
                projectId,
                filePath,
                File.Exists(filePath),
                extension,
                mode));

        // Excel 檔有多個工作表時，畫面請使用者選科目配對所在的工作表，例如工作底稿的「自動化工具-科目配對資訊」。
        // 沒有指定時讀第一個工作表。
        var sheetName = PayloadReader.GetOptionalString(payload, "sheetName");
        if (sheetName is not null && extension != ".xlsx")
        {
            throw JetPayloadRejection.Create(JetErrorCodes.InvalidPayload, "sheet_name_not_applicable");
        }

        var request = new TabularSourceRequest(filePath, SheetName: sheetName)
        {
            // 有公式、卻沒有存計算結果的格數，匯入完成後寫進提醒。
            FormulasWithoutResult = new FormulaWithoutResultTally()
        };
        var source = new ImportSourceDescriptor(filePath, fileName, sheetName, null, null);
        // 引號內換行的提醒也適用科目配對檔。
        var lineBreaks = new QuotedLineBreakTally();
        // Excel 開著的檔案照樣匯入最後一次存檔的內容，匯入完成後提醒。
        var openElsewhereWarnings = ImportMessages.SourceFilesOpenElsewhere(_reader, [(filePath, fileName)]);

        var facts = await Task.Run(
            async () =>
            {
                var effectiveRequest = request;
                var columns = await _reader.ReadColumnsAsync(effectiveRequest, cancellationToken);
                AccountMappingProjection projection;
                try
                {
                    projection = JetAuditProgram.PrepareAccountMappingProjection(columns, categorySnapshot);
                }
                catch (JetActionException) when (extension == ".xlsx")
                {
                    // 舊版 JET 的科目配對範本，標頭在第 3 列、資料從第 4 列開始。
                    // 標頭在第 1 列的檔案（例如工作底稿的「自動化工具-科目配對資訊」工作表、一般 CSV）照第 1 列讀，只在第 1 列無法辨識時才改成略過兩列。
                    // 略過的兩列是舊範本固定的版面，使用者沒有在畫面上指定欄名列，所以標成 FixedLeadingRows。
                    effectiveRequest = request with { LeadingRowsToSkip = 2, FixedLeadingRows = true };
                    columns = await _reader.ReadColumnsAsync(effectiveRequest, cancellationToken);
                    projection = JetAuditProgram.PrepareAccountMappingProjection(columns, categorySnapshot);
                }

                var rows = lineBreaks.Tally(_reader.ReadRowsAsync(effectiveRequest, cancellationToken), cancellationToken);
                return await repositories.ReferenceDataFacts.ExecuteAsync(
                    plan,
                    source,
                    columns,
                    projection,
                    rows,
                    cancellationToken);
            },
            cancellationToken);
        var result = JetAuditProgram.Finalize(plan, facts);
        var lineBreakWarning = lineBreaks.Warning(fileName, sourceNo: 1, _logger);
        string[] warnings =
        [
            .. openElsewhereWarnings,
            .. lineBreakWarning is null ? Array.Empty<string>() : [lineBreakWarning],
            .. ImportMessages.FormulaWithoutResult(fileName, request.FormulasWithoutResult)
        ];
        var mutationState = await WorkflowResultStateSupport.AfterMutationAsync(projectId, repositories.Results, repositories.ResultStaleStates,
            repositories.FilterScenarios, repositories.ReportStore, plan.Effects, _logger);
        AccountMappingDifferenceCounts? differences = null;
        try
        {
            differences = await repositories.AccountMappingDifferences.CountAsync(projectId, CancellationToken.None);
        }
        catch (Exception error)
        {
            // 寫入已經完成，摘要之後可以從清單重算，所以這裡不能讓畫面誤以為匯入失敗。
            if (_logger is not null) DifferenceSummaryFailed(_logger, error.GetType().Name);
        }
        return new
        {
            batchId = result.Import.BatchId,
            rowCount = result.Import.RowCount,
            columns = result.Import.Columns,
            fileName = result.Import.FileName,
            importedUtc = result.Import.ImportedUtc,
            hasAnyCategory = result.State.HasAnyCategory,
            hasRevenue = result.State.HasRevenue,
            hasCounterpart = result.State.HasCounterpart,
            blankCategoryCount = result.State.BlankCategoryCount,
            // 匯入後案件的科目分類，和 project.load 的 accountCategory 同一個形狀。匯入檔帶來新的分類名稱時已經包含新增的自訂分類。
            accountCategory = new
            {
                revision = result.Import.Categories.Revision,
                categories = result.Import.Categories.Categories
            },
            mappingOnlyCount = differences?.MappingOnlyCount,
            unmappedCount = differences?.UnmappedCount,
            columnMappingWarning = result.ColumnMappingWarning,
            // warnings 收全部的提醒。檔案開著的那則提醒另外列一份，畫面放在「用 Excel 配對」的結果旁。
            warnings,
            openElsewhereWarnings,
            invalidatedResults = mutationState.InvalidatedResults,
            staleState = mutationState.StaleState,
            reports = mutationState.Reports,
            reportWarning = mutationState.ReportWarning
        };
    }

    [LoggerMessage(EventName = "import.account_mapping.summary_failed", Level = LogLevel.Warning, Message = "Account mapping import committed; difference summary unavailable. Error type: {error_type}")]
    private static partial void DifferenceSummaryFailed(ILogger logger, string error_type);
}
