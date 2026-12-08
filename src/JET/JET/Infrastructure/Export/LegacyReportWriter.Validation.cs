using System.Text.Json;
using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using JET.AuditCore;
using JET.Domain;

namespace JET.Infrastructure;

internal sealed partial class LegacyReportWriter
{
    // 舊版 JET 在資料驗證報告摘要頁的六個格子依條件加上的黃色底。
    private static readonly WorkbookStylePatch ValidationSummaryDifferenceFill =
        new(FillForegroundArgb: "FFFFFF00");

    Task<ExportStats> IValidationReportWriter.WriteAsync(
        Stream output,
        ValidationReportContext context,
        ValidationReportProjection projection,
        ValidationReportPlan plan,
        FieldInfoProjection fieldInfo,
        ReportWorkbookMetadata workbookMetadata,
        string operatorId,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        ReportWorkbookMetadataInvariant.Validate(workbookMetadata);
        return WritePlannedCoreAsync(
            output,
            context,
            projection,
            plan,
            fieldInfo,
            workbookMetadata,
            operatorId,
            cancellationToken,
            progress);
    }

    private async Task<ExportStats> WritePlannedCoreAsync(
        Stream output,
        ValidationReportContext context,
        ValidationReportProjection projection,
        ValidationReportPlan plan,
        FieldInfoProjection fieldInfo,
        ReportWorkbookMetadata workbookMetadata,
        string operatorId,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(fieldInfo);
        if (!plan.IsFinalized)
        {
            throw new InvalidOperationException("Validation workbook plan 必須先 Finalize。");
        }

        var glBatch = await imports.GetLatestBatchAsync(
            context.Project.ProjectId, DatasetKind.Gl, cancellationToken).ConfigureAwait(false);
        var tbBatch = await imports.GetLatestBatchAsync(
            context.Project.ProjectId, DatasetKind.Tb, cancellationToken).ConfigureAwait(false);
        var glMapping = await mappings.FindAsync(
            context.Project.ProjectId, DatasetKind.Gl, cancellationToken).ConfigureAwait(false);
        var tbMapping = await mappings.FindAsync(
            context.Project.ProjectId, DatasetKind.Tb, cancellationToken).ConfigureAwait(false);
        var metadata = glMapping is not null && tbMapping is not null
            ? MappingMetadataCodec.Encode(glMapping, tbMapping)
            : null;

        return await ReportTemplatePackage.FillDirectStreamingAsync(
            _templates,
            ReportTemplateCatalog.Validation,
            output,
            ["ValidationReport", MappingMetadataFormat.WorksheetName, WorkingPaperSheetCatalog.CompletenessDifference],
            (editor, ct) => FillValidationTemplateAsync(
                editor,
                context,
                projection,
                plan,
                fieldInfo,
                glBatch,
                tbBatch,
                metadata,
                workbookMetadata,
                operatorId,
                ct,
                progress),
            cancellationToken,
            _layout).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<SheetStat>> FillValidationTemplateAsync(
        DirectTemplateWorkbookEditor editor,
        ValidationReportContext context,
        ValidationReportProjection projection,
        ValidationReportPlan plan,
        FieldInfoProjection fieldInfo,
        ImportBatchInfo? glBatch,
        ImportBatchInfo? tbBatch,
        string? mappingMetadata,
        ReportWorkbookMetadata workbookMetadata,
        string operatorId,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        var stats = new List<SheetStat>();
        var stylesPart = editor.Document.WorkbookPart?.WorkbookStylesPart
            ?? throw new InvalidDataException("Validation template has no styles part.");
        var legacyStyles = WorkbookStyleMap.Append(stylesPart, LegacyReportStyles.Build());
        var fieldInfoStyles = WorkbookStyleMap.Append(stylesPart, FormalFieldInfoStyles.Build());
        EditValidationSummary(
            editor,
            context,
            projection,
            plan.RequireDetail(ValidationReportDetailKind.UnbalancedVoucherEntry).Emit,
            glBatch,
            tbBatch,
            operatorId,
            cancellationToken);
        AddStat(stats, new SheetStat("ValidationReport", 0), progress);

        EmitFieldInfoDirect(
            editor,
            fieldInfo,
            mappingMetadata,
            fieldInfoStyles,
            cancellationToken,
            out var fieldInfoStat);
        AddStat(stats, fieldInfoStat, progress);

        await EmitCompletenessDiffExplanationDirectAsync(
            editor,
            stats,
            context.Project,
            plan.EmitCompletenessExplanation,
            cancellationToken,
            progress).ConfigureAwait(false);
        AddStat(stats, new SheetStat("完整性測試出現差異時之指引", 0), progress);

        var document = editor.Document;
        var sheets = editor.Sheets;
        await EmitBlankDetailFromPlanAsync(
            document, sheets, stats, context.Project, workbookMetadata.GlMapping, plan,
            ValidationReportDetailKind.BlankAccountNumber, BlankRecordCategory.BlankAccountNumber,
            "V_Report 1", legacyStyles, RawSheetAutoFitMode.LegacyFirstTwenty,
            cancellationToken, progress).ConfigureAwait(false);
        await EmitBlankDetailFromPlanAsync(
            document, sheets, stats, context.Project, workbookMetadata.GlMapping, plan,
            ValidationReportDetailKind.BlankVoucherNumber, BlankRecordCategory.BlankVoucherNumber,
            "V_Report 2", legacyStyles, RawSheetAutoFitMode.LegacyFirstTwenty,
            cancellationToken, progress).ConfigureAwait(false);
        await EmitBlankDetailFromPlanAsync(
            document, sheets, stats, context.Project, workbookMetadata.GlMapping, plan,
            ValidationReportDetailKind.BlankDescription, BlankRecordCategory.BlankDescription,
            "V_Report 3", legacyStyles, RawSheetAutoFitMode.LegacyFirstTwenty,
            cancellationToken, progress).ConfigureAwait(false);
        // 驗證時傳票核准日不可用，計畫就不讀這份明細。
        await EmitBlankDetailFromPlanAsync(
            document, sheets, stats, context.Project, workbookMetadata.GlMapping, plan,
            ValidationReportDetailKind.ApprovalDateNotInPeriod,
            BlankRecordCategory.ApprovalDateNotInPeriod,
            "V_Report 4", legacyStyles, RawSheetAutoFitMode.LegacyFirstTwenty,
            cancellationToken, progress).ConfigureAwait(false);

        // V_Report 5 是舊版 JET 固定產出的全科目調節表，不受異常明細的門檻影響。
        await EmitCompletenessReportAsync(
            document,
            sheets,
            stats,
            context.Project,
            projection.CompletenessNaNote is null,
            legacyStyles,
            cancellationToken,
            progress).ConfigureAwait(false);

        if (plan.RequireDetail(ValidationReportDetailKind.UnbalancedVoucherEntry).Emit)
        {
            await EmitUnbalancedGlReportAsync(
                document,
                sheets,
                stats,
                context.Project,
                workbookMetadata.GlMapping,
                legacyStyles,
                cancellationToken,
                progress).ConfigureAwait(false);
        }

        await EmitSourceQualitySheetsAsync(
            document,
            sheets,
            stats,
            context.Project.ProjectId,
            legacyStyles,
            cancellationToken,
            progress).ConfigureAwait(false);

        ReportWorkbookMetadataWorksheet.Append(document, workbookMetadata, cancellationToken);

        document.WorkbookPart!.RequiredWorkbook().Save();
        return stats;
    }

    private async Task EmitBlankDetailFromPlanAsync(
        SpreadsheetDocument document,
        Sheets sheets,
        List<SheetStat> stats,
        ReportDocumentContext context,
        CommittedMapping glMapping,
        ValidationReportPlan plan,
        ValidationReportDetailKind detailKind,
        BlankRecordCategory category,
        string sheetName,
        WorkbookStyleMap legacyStyles,
        RawSheetAutoFitMode autoFitMode,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        var detail = plan.RequireDetail(detailKind);
        if (!detail.Emit)
        {
            return;
        }

        await EmitNullReportIfNeededAsync(
            document,
            sheets,
            stats,
            context,
            glMapping,
            category,
            sheetName,
            detail.Count,
            legacyStyles,
            autoFitMode,
            cancellationToken,
            progress).ConfigureAwait(false);
    }

    private static void EditValidationSummary(
        DirectTemplateWorkbookEditor editor,
        ValidationReportContext context,
        ValidationReportProjection projection,
        bool emitUnbalancedDetail,
        ImportBatchInfo? glBatch,
        ImportBatchInfo? tbBatch,
        string operatorId,
        CancellationToken cancellationToken)
    {
        // 「核准日不在期間」照驗證結果寫。筆數是 null 表示驗證時傳票核准日不可用，報告寫 N/A，不另外依目前的配對判斷。
        var approvalDateNotInPeriodCount = projection.ApprovalDateNotInPeriodCount;
        editor.RewriteWorksheetPart(
            "ValidationReport",
            (part, ct) =>
            {
                var allowed = new List<string>
                {
                    "E1", "E2", "E3", "E4", "E5",
                    "E9", "E10", "E11", "E12", "E13", "E14", "E15",
                    "D20", "D21", "D22", "D23", "D24", "D25"
                };
                if (approvalDateNotInPeriodCount is null)
                {
                    allowed.Add("E23");
                }

                if (projection.CompletenessNaNote is not null)
                {
                    allowed.Add("E24");
                }

                var worksheet = part.RequiredWorksheet();
                var cells = new DirectTemplateCellEditor(
                    worksheet,
                    allowed,
                    editor.StylePatcher);
                cells.SetText("E1", $"Client: {context.Project.CompanyName}");
                cells.SetText("E2", $"Year End: {context.Project.PeriodEnd}");
                cells.Clear("E3");
                cells.SetText("E4", $"Prepared by: {operatorId}");
                cells.SetText("E5", string.Create(CultureInfo.InvariantCulture, $"Prepared date: {context.PreparedDate:yyyy/MM/dd}"));
                cells.SetText("E9", glBatch is null
                    ? "N/A"
                    : Path.GetFileName(glBatch.SourceFileName));
                // E10 照舊版寫借貸淨額的絕對值，差額不到 0.01 時寫 0。
                cells.SetNumber("E10", ValidationProcedures.DisplayedNetDifference(projection.Net));
                cells.SetNumber("E11", projection.TotalDebit);
                cells.SetNumber("E12", projection.TotalCredit);
                cells.SetNumber("E13", projection.GlRowCount);
                cells.SetText("E14", tbBatch is null
                    ? "N/A"
                    : Path.GetFileName(tbBatch.SourceFileName));
                if (tbBatch is null)
                {
                    cells.SetText("E15", "N/A");
                }
                else
                {
                    cells.SetNumber("E15", tbBatch.RowCount);
                }

                cells.SetNumber(
                    "D20",
                    projection.BlankAccountNumberCount,
                    projection.BlankAccountNumberCount > 0
                        ? ValidationSummaryDifferenceFill
                        : null);
                cells.SetNumber(
                    "D21",
                    projection.BlankVoucherNumberCount,
                    projection.BlankVoucherNumberCount > 0
                        ? ValidationSummaryDifferenceFill
                        : null);
                cells.SetNumber(
                    "D22",
                    projection.BlankDescriptionCount,
                    projection.BlankDescriptionCount > 0
                        ? ValidationSummaryDifferenceFill
                        : null);
                if (approvalDateNotInPeriodCount is { } count)
                {
                    cells.SetNumber(
                        "D23",
                        count,
                        count > 0
                            ? ValidationSummaryDifferenceFill
                            : null);
                }
                else
                {
                    cells.SetText("D23", "N/A");
                    cells.SetText("E23", "未設定傳票核准日欄位");
                }
                // 沒有 TB 時逐科目比對無法執行，比照核准日那一列寫 N/A 並註明原因。
                if (projection.CompletenessNaNote is { } completenessNote)
                {
                    cells.SetText("D24", "N/A");
                    cells.SetText("E24", completenessNote);
                }
                else
                {
                    cells.SetNumber(
                        "D24",
                        projection.CompletenessDiffAccountCount,
                        projection.CompletenessDiffAccountCount > 0
                            ? ValidationSummaryDifferenceFill
                            : null);
                }
                // D25 寫的是借貸不平的傳票張數，和驗證摘要的數字相同。這些傳票的分錄總筆數只記在 ValidationReportPlan 裡，
                // 專門用來檢查 V_Report 6 的明細列數有沒有超過上限。
                cells.SetNumber(
                    "D25",
                    projection.UnbalancedVoucherCount,
                    emitUnbalancedDetail
                        ? ValidationSummaryDifferenceFill
                        : null);
                // 主表照舊版加上工作表保護，不設密碼，和欄位資訊頁一樣。
                cells.ProtectSheet();
                cells.EnsureAllAllowedCellsWereEdited();
                // 摘要頁的 dimension 依寫完的格子重算，和條件篩選報告的摘要頁相同。這一頁沒有加列時和範本相同。
                SheetUsedRange.RefreshDimension(worksheet);
                ExcelText.SaveWorksheet(part);
                ct.ThrowIfCancellationRequested();
            },
            cancellationToken);
    }

    private static void EmitFieldInfoDirect(
        DirectTemplateWorkbookEditor editor,
        FieldInfoProjection projection,
        string? mappingMetadata,
        WorkbookStyleMap styles,
        CancellationToken cancellationToken,
        out SheetStat stat)
    {
        var defaultStyle = styles.Map(FormalFieldInfoStyles.Default);
        var boldStyle = styles.Map(FormalFieldInfoStyles.Bold);
        var wrappedStyle = styles.Map(FormalFieldInfoStyles.Wrapped);
        var tbHeaderStyle = editor.StylePatcher.Patch(
            boldStyle,
            FormalFieldInfoAppearance.TbHeader);
        var glHeaderStyle = editor.StylePatcher.Patch(
            boldStyle,
            FormalFieldInfoAppearance.GlHeader);
        SheetStat? result = null;
        editor.RewriteEmptyWorksheet(
            MappingMetadataFormat.WorksheetName,
            (part, ct) =>
            {
                var headers = new[]
                {
                    "配對前欄位名稱", "欄位型態", "文字長度", "小數位數", "配對後欄位名稱"
                };
                var allRows = projection.TbRows.Concat(projection.GlRows).ToArray();
                var widths = new[]
                {
                    AutoFitWidth(new[] { "TB檔案配對前後欄位對照表", "GL檔案配對前後欄位對照表", headers[0] }
                        .Concat(allRows.Select(row => row.DisplayName))),
                    AutoFitWidth(new[] { headers[1] }.Concat(allRows.Select(row => row.FieldType))),
                    AutoFitWidth(new[] { headers[2] }.Concat(allRows.Select(row => row.TextLength?.ToString(CultureInfo.InvariantCulture)))),
                    AutoFitWidth(new[] { headers[3] }.Concat(allRows.Select(row => row.DecimalPlaces?.ToString(CultureInfo.InvariantCulture)))),
                    AutoFitWidth(new[] { headers[4] }.Concat(allRows.Select(row => row.ActualFieldName)))
                };
                widths[0] = Math.Min(widths[0], FormalFieldInfoAppearance.NameColumnMaxWidth);
                var headerHeight = FormalWorkbookTypography.RowHeight(FormalFieldInfoAppearance.HeaderFontSize);
                using var sheet = new ReportSheetWriter(
                    MappingMetadataFormat.WorksheetName,
                    part,
                    FieldInfoUsedRange(projection, mappingMetadata is not null),
                    [
                        new ReportColumn(1, 1, widths[0], BestFit: true),
                        new ReportColumn(2, 2, widths[1], BestFit: true),
                        new ReportColumn(3, 3, widths[2], BestFit: true),
                        new ReportColumn(4, 4, widths[3], BestFit: true),
                        new ReportColumn(5, 5, widths[4], BestFit: true),
                        new ReportColumn(6, 8, 2, Hidden: true)
                    ],
                    new ReportSheetOptions(
                        PageMargins: StandardMargins,
                        DefaultRowHeight: FormalWorkbookTypography.RowHeight(FormalFieldInfoStyles.BaseFontSize)));
                // 第一列只放隱藏的配對資料（F 到 H 欄）。A1 不寫舊版的版本字樣 V.2019，底稿與驗證報告都一樣。
                // 其餘各列的列號和舊版相同。
                var firstRow = new List<Cell>();
                if (mappingMetadata is not null)
                {
                    // 隱藏的配對資料用 0 號樣式，不能沿用看得見的表頭那種自動換行的樣式。
                    // 不然很長的 JSON 會把第 1 列撐高。
                    firstRow.Add(sheet.VerbatimTextCell(1, 6, MappingMetadataFormat.Marker, 0));
                    firstRow.Add(sheet.NumberCell(1, 7, MappingMetadataFormat.CurrentVersion, 0));
                    firstRow.Add(sheet.VerbatimTextCell(1, 8, mappingMetadata, 0));
                }
                sheet.WriteFixedRow(1, firstRow);
                // TB 與 GL 的標題列都不合併儲存格，和底稿一致。
                sheet.WriteFixedRow(2,
                    [sheet.TextCell(2, 1, "TB檔案配對前後欄位對照表", boldStyle)]);
                WriteFieldInfoHeader(sheet, 3, headers, tbHeaderStyle, headerHeight);
                uint rowIndex = 4;
                foreach (var row in projection.TbRows)
                {
                    ct.ThrowIfCancellationRequested();
                    WriteFieldInfoRow(sheet, rowIndex++, row, defaultStyle, wrappedStyle, widths[0]);
                }

                // 原有報表格式在這裡有兩列實際存在的空白列，所以要真的寫出 Row，
                // 只跳過 row index 不夠。
                sheet.WriteFixedRow(rowIndex++, []);
                sheet.WriteFixedRow(rowIndex++, []);
                var glTitleRow = rowIndex++;
                sheet.WriteFixedRow(glTitleRow,
                    [sheet.TextCell(glTitleRow, 1, "GL檔案配對前後欄位對照表", boldStyle)]);
                WriteFieldInfoHeader(sheet, rowIndex++, headers, glHeaderStyle, headerHeight);
                foreach (var row in projection.GlRows)
                {
                    ct.ThrowIfCancellationRequested();
                    WriteFieldInfoRow(sheet, rowIndex++, row, defaultStyle, wrappedStyle, widths[0]);
                }
                sheet.Protect();
                result = sheet.CloseAndSummarize(ct) with
                {
                    RowsWritten = projection.TbRows.Count + projection.GlRows.Count
                };
            },
            cancellationToken);
        stat = result ?? throw new InvalidOperationException("Field Info writer did not produce stats.");
    }

    /// <summary>
    /// 欄位資訊頁寫出的格子範圍。第 1 列只有隱藏的配對資料 F1:H1，沒有配對資料時整列沒有格子。
    /// 第 2 列起是 A 到 E 欄的 TB 與 GL 兩張對照表：TB 標題、表頭、TB 各列，兩列空白列，GL 標題、表頭、GL 各列。
    /// </summary>
    private static SheetUsedRange FieldInfoUsedRange(FieldInfoProjection projection, bool hasMappingMetadata)
    {
        var lastRow = checked(7U + (uint)projection.TbRows.Count + (uint)projection.GlRows.Count);
        var tables = SheetUsedRange.Of(2, 1, lastRow, 5);
        return hasMappingMetadata
            ? tables.Union(SheetUsedRange.Of(1, 6, 1, 8))
            : tables;
    }

    private static void WriteFieldInfoHeader(
        ReportSheetWriter sheet,
        uint rowIndex,
        IReadOnlyList<string> headers,
        uint style,
        double height) =>
        sheet.WriteFixedRow(
            rowIndex,
            headers.Select((header, index) =>
                sheet.TextCell(rowIndex, (uint)index + 1, header, style)).ToArray(),
            height: height);

    private static void WriteFieldInfoRow(
        ReportSheetWriter sheet,
        uint rowIndex,
        FieldInfoRow row,
        uint style,
        uint wrappedStyle,
        double nameColumnWidth)
    {
        var nameLines = FormalFieldInfoAppearance.NameLineCount(row.DisplayName, nameColumnWidth);
        var cells = new List<Cell>
        {
            sheet.TextCell(rowIndex, 1, row.DisplayName, nameLines > 1 ? wrappedStyle : style),
            sheet.TextCell(rowIndex, 2, row.FieldType, style)
        };
        cells.Add(row.TextLength is { } textLength
            ? sheet.NumberCell(rowIndex, 3, textLength, style)
            : sheet.BlankCell(rowIndex, 3, style));
        cells.Add(row.DecimalPlaces is { } decimals
            ? sheet.NumberCell(rowIndex, 4, decimals, style)
            : sheet.BlankCell(rowIndex, 4, style));
        cells.Add(sheet.TextCell(rowIndex, 5, row.ActualFieldName, style));
        sheet.WriteDataRow(
            rowIndex,
            cells,
            height: nameLines > 1
                ? FormalWorkbookTypography.RowHeight(FormalFieldInfoStyles.BaseFontSize, nameLines)
                : null);
    }

    private static double AutoFitWidth(IEnumerable<string?> values)
    {
        var maximum = values
            .Where(value => !string.IsNullOrEmpty(value))
            .Select(ExcelDisplayWidth.Measure)
            .DefaultIfEmpty(0D)
            .Max();
        return ExcelDisplayWidth.ToColumnWidth(maximum);
    }

    private async Task EmitCompletenessDiffExplanationDirectAsync(
        DirectTemplateWorkbookEditor editor,
        List<SheetStat> stats,
        ReportDocumentContext context,
        bool emit,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        if (!emit)
        {
            editor.RemoveWorksheet(WorkingPaperSheetCatalog.CompletenessDifference, cancellationToken);
            return;
        }

        // 差異科目用一個查詢依序讀完，各科目的彙總只算一次。先全部寫進暫存檔，知道有幾個科目，
        // 開每一頁時才寫得出那一頁的使用範圍。這張表一列是一個科目，資料量不大。
        using var differences = RawReportSpool.Create(CompletenessDiffSpoolColumns);
        await foreach (var item in StreamCompletenessDifferences(context, cancellationToken)
                           .WithCancellation(cancellationToken)
                           .ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            differences.Append(
            [
                item.AccountNumber,
                item.AccountName,
                item.DiffScaled.ToString(CultureInfo.InvariantCulture)
            ]);
        }
        differences.Complete();
        if (differences.RowCount == 0)
        {
            // 儲存的驗證結果說有差異科目，但目前的資料查不到任何一列，表示來源資料在驗證之後變了，問題不在範本。
            // 錯誤碼和 MissingRawGlSource 一樣用 StaleResult。如果丟 InvalidDataException，
            // 填範本的外層會把它回報成無法填入內附的範本。
            throw new JetActionException(
                JetErrorCodes.StaleResult,
                "完整性差異科目已與目前資料不一致，請按「重新執行驗證」後再產出報告。");
        }

        WorksheetPart? rewrittenPart = null;
        editor.RewriteWorksheetPart(
            WorkingPaperSheetCatalog.CompletenessDifference,
            (part, _) => rewrittenPart = part,
            cancellationToken);
        // RewriteWorksheetPart 會同步呼叫上面的回呼，回到這裡時一定已經取得工作表。
        WorksheetPart templatePart = rewrittenPart!;
        var templateWorksheet = templatePart.RequiredWorksheet();
        var staticCells = new DirectTemplateCellEditor(
            templateWorksheet,
            ["A1", "A2", "A3"]);
        staticCells.SetText("A1", $"公司名稱 : {context.CompanyName}");
        staticCells.SetText(
            "A2",
            $"測試資料期間 :  {context.PeriodStart} ~ {context.PeriodEnd}");
        staticCells.SetText(
            "A3",
            $"財務報表準備期間 - 開始日 : {DisplayPrepStartDate(context.PrepStartDate)}");
        staticCells.EnsureAllAllowedCellsWereEdited();
        var cellStyles = ResolveCompletenessDiffCellStyles(editor, templateWorksheet);
        UnlockCompletenessDiffColumns(editor, templateWorksheet);
        var continuationPrototype = (Worksheet)templateWorksheet.CloneNode(true);

        var partNumber = 1;
        uint rowIndex = CompletenessDiffFirstRow;
        var sheetName = WorkingPaperSheetCatalog.CompletenessDifference;
        var currentPart = templatePart;
        DirectTemplateStreamingSheetWriter? sheet = new(
            sheetName,
            templatePart,
            firstDynamicRow: CompletenessDiffFirstRow,
            CompletenessDiffPageRange(differences.RowCount, partNumber),
            ensureProtection: true);
        try
        {
            foreach (var values in differences.ReadRows(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (rowIndex > _continuationRowLimit)
                {
                    AddStat(stats, sheet.CloseAndSummarize(cancellationToken), progress);
                    sheet.Dispose();

                    partNumber++;
                    rowIndex = CompletenessDiffFirstRow;
                    sheetName = SeriesName(WorkingPaperSheetCatalog.CompletenessDifference, partNumber);
                    var continuationPart = editor.AppendWorksheetClone(
                        templatePart,
                        continuationPrototype,
                        sheetName,
                        cancellationToken);
                    currentPart = continuationPart;
                    sheet = new DirectTemplateStreamingSheetWriter(
                        sheetName,
                        continuationPart,
                        firstDynamicRow: CompletenessDiffFirstRow,
                        CompletenessDiffPageRange(differences.RowCount, partNumber),
                        ensureProtection: true);
                }

                var cells = CompletenessDiffCells(
                    currentPart,
                    rowIndex,
                    values,
                    context.MoneyScale,
                    cellStyles);
                sheet.WriteDataRow(rowIndex, cells);
                rowIndex++;
                ReportIntermediateRows(stats, sheetName, (long)rowIndex - CompletenessDiffFirstRow, progress);
            }

            // 舊版 JET 鎖 B17:D 到「17 加差異科目數」那一列，比最後一筆多一列，所以這一列補上鎖定的空白格。
            // 若最後一筆剛好寫在列數上限，就沒有下一列需要補上。
            if (rowIndex <= _continuationRowLimit)
            {
                sheet.WriteFixedRow(
                    rowIndex,
                    [
                        DirectBlankCell(rowIndex, 2, cellStyles.AccountNumber),
                        DirectBlankCell(rowIndex, 3, cellStyles.AccountName),
                        DirectBlankCell(rowIndex, 4, cellStyles.Difference)
                    ]);
            }

            AddStat(stats, sheet.CloseAndSummarize(cancellationToken), progress);
            sheet.Dispose();
            sheet = null;
        }
        finally
        {
            sheet?.Dispose();
        }
    }

    /// <summary>step1-3 差異表的第一筆資料列，上面是範本的固定列。</summary>
    private const uint CompletenessDiffFirstRow = 17;

    /// <summary>step1-3 差異表的一列有 A 到 H 共 8 欄。</summary>
    private const uint CompletenessDiffColumnCount = 8;

    /// <summary>差異科目寫進暫存檔時的三欄：科目編號、科目名稱與差異金額（放大成整數的值，用不受地區設定影響的寫法）。</summary>
    private static readonly string[] CompletenessDiffSpoolColumns = ["AccountNumber", "AccountName", "DiffScaled"];

    /// <summary>
    /// step1-3 差異表第 <paramref name="part"/> 頁資料列的格子範圍，不含範本的固定列。
    /// 差異科目從第 17 列起一列一個科目，寫滿 A 到 H 欄，寫到續頁的列數上限就換到下一頁。
    /// 舊版 JET 在最後一筆的下一列多鎖 B 到 D 欄，所以那一列也寫出 B 到 D 欄的空白格。最後一筆剛好在列數上限時沒有這一列。
    /// </summary>
    private SheetUsedRange CompletenessDiffPageRange(long totalRows, int part)
    {
        var rows = PageRowCount(totalRows, part, _continuationRowLimit - CompletenessDiffFirstRow + 1U);
        var lastDataRow = CompletenessDiffFirstRow + rows - 1U;
        var range = SheetUsedRange.Of(CompletenessDiffFirstRow, 1, lastDataRow, CompletenessDiffColumnCount);
        return lastDataRow < _continuationRowLimit
            ? range.Union(SheetUsedRange.Of(lastDataRow + 1U, 2, lastDataRow + 1U, 4))
            : range;
    }

    private static IReadOnlyList<Cell> CompletenessDiffCells(
        WorksheetPart part,
        uint rowIndex,
        IReadOnlyList<string?> values,
        int moneyScale,
        CompletenessDiffCellStyles styles) =>
        [
            DirectBlankCell(rowIndex, 1, styles.LeadingBlank),
            DirectTextCell(part, rowIndex, 2, values[0], styles.AccountNumber),
            DirectTextCell(part, rowIndex, 3, values[1], styles.AccountName),
            DirectNumberCell(
                rowIndex,
                4,
                Display(
                    long.Parse(
                        values[2] ?? throw new InvalidDataException("Completeness difference spool is missing an amount."),
                        NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture),
                    moneyScale),
                styles.Difference),
            DirectBlankCell(rowIndex, 5, styles.Explanation),
            DirectBlankCell(rowIndex, 6, styles.Reconciliation),
            DirectBlankCell(rowIndex, 7, styles.RemainingDifference),
            DirectBlankCell(rowIndex, 8, styles.TrailingBlank)
        ];

    private static CompletenessDiffCellStyles ResolveCompletenessDiffCellStyles(
        DirectTemplateWorkbookEditor editor,
        Worksheet worksheet)
    {
        var columns = worksheet.GetFirstChild<Columns>()?.Elements<Column>().ToArray()
            ?? throw new InvalidDataException("Completeness explanation template has no columns.");

        uint Prototype(uint columnIndex)
        {
            var column = columns.SingleOrDefault(item =>
                item.Min?.Value <= columnIndex && item.Max?.Value >= columnIndex)
                ?? throw new InvalidDataException(
                    $"Completeness explanation template has no style for column {columnIndex}.");
            return column.Style?.Value ?? 0U;
        }

        return new CompletenessDiffCellStyles(
            editor.EnsureProtectionStyle(Prototype(1), locked: false),
            editor.EnsureProtectionStyle(Prototype(2), locked: true),
            editor.EnsureProtectionStyle(Prototype(3), locked: true),
            editor.EnsureProtectionStyle(Prototype(4), locked: true),
            editor.EnsureProtectionStyle(Prototype(5), locked: false),
            editor.EnsureProtectionStyle(Prototype(6), locked: false),
            editor.EnsureProtectionStyle(Prototype(7), locked: false),
            editor.EnsureProtectionStyle(Prototype(8), locked: false));
    }

    /// <summary>
    /// 舊版 JET 先解鎖整張表，只鎖差異科目的 B 到 D 欄。範本各欄的預設樣式沒有寫保護設定，
    /// 工作表保護後等於鎖定。這裡換成不鎖定的版本，沒有寫值的格子才可以填。
    /// </summary>
    private static void UnlockCompletenessDiffColumns(
        DirectTemplateWorkbookEditor editor,
        Worksheet worksheet)
    {
        var columns = worksheet.GetFirstChild<Columns>()
            ?? throw new InvalidDataException("Completeness explanation template has no columns.");
        foreach (var column in columns.Elements<Column>())
        {
            column.Style = editor.EnsureProtectionStyle(column.Style?.Value ?? 0U, locked: false);
        }
    }

    private sealed record CompletenessDiffCellStyles(
        uint LeadingBlank,
        uint AccountNumber,
        uint AccountName,
        uint Difference,
        uint Explanation,
        uint Reconciliation,
        uint RemainingDifference,
        uint TrailingBlank);

    private static Cell DirectTextCell(
        WorksheetPart part,
        uint row,
        uint column,
        string? value,
        uint style)
    {
        var cell = DirectBlankCell(row, column, style);
        if (!string.IsNullOrEmpty(value))
        {
            ExcelText.SetText(cell, value, part);
        }
        return cell;
    }

    private static Cell DirectNumberCell(
        uint row,
        uint column,
        decimal value,
        uint style) =>
        new()
        {
            CellReference = ReportSheetWriter.Reference(column, row),
            StyleIndex = style,
            DataType = CellValues.Number,
            CellValue = new CellValue(value.ToString(CultureInfo.InvariantCulture))
        };

    private static Cell DirectBlankCell(
        uint row,
        uint column,
        uint style) =>
        new()
        {
            CellReference = ReportSheetWriter.Reference(column, row),
            StyleIndex = style
        };

    private async Task EmitNullReportIfNeededAsync(
        SpreadsheetDocument document,
        Sheets sheets,
        List<SheetStat> stats,
        ReportDocumentContext context,
        CommittedMapping glMapping,
        BlankRecordCategory category,
        string sheetName,
        long count,
        WorkbookStyleMap legacyStyles,
        RawSheetAutoFitMode autoFitMode,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        if (count <= 0)
        {
            return;
        }

        // 一類的全部明細用一個查詢讀完 entry_id，再分批取回原始欄位。讀出的分錄與順序和畫面逐頁讀完相同。
        var entryIds = new BufferedEntryIds(ct => blankRecords.StreamEntryIdsAsync(
            context.ProjectId, category, context.PeriodStart, context.PeriodEnd, ct));
        await EmitRawPagedSheetsAsync(
            document,
            sheets,
            stats,
            context.ProjectId,
            glMapping,
            sheetName,
            entryIds.ReadPageAsync,
            entryId => entryId,
            legacyStyles,
            autoFitMode,
            cancellationToken,
            progress,
            RawSheetAppearanceMode.ExportDatabase);
    }

    private async Task EmitSourceQualitySheetsAsync(
        SpreadsheetDocument document,
        Sheets sheets,
        List<SheetStat> stats,
        string projectId,
        WorkbookStyleMap legacyStyles,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        const string baseName = "Source_Quality";
        string[] headers =
        [
            "CATEGORY",
            "SOURCE_ROW_NUMBER",
            "SOURCE_LABEL",
            "DOCUMENT_NUMBER",
            "ACCOUNT_CODE",
            "GL_DATE",
            "DESCRIPTION"
        ];
        ReportSheetStarted(stats, baseName, progress);
        using var spool = RawReportSpool.Create(headers);
        await foreach (var row in sourceQualityFindings.StreamAsync(projectId, cancellationToken)
                           .WithCancellation(cancellationToken)
                           .ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            spool.Append(SourceQualityValues(row));
        }
        spool.Complete();

        var columns = headers.Select((header, index) => new ReportColumn(
            checked((uint)index + 1U),
            checked((uint)index + 1U),
            spool.Widths[index],
            BestFit: true)).ToArray();

        var part = 1;
        var rowIndex = 2U;
        var sheetName = SeriesName(baseName, part);
        ReportSheetWriter? sheet = OpenSourceQualitySheet(sheetName, part);
        try
        {
            foreach (var values in spool.ReadRows(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (rowIndex > _continuationRowLimit)
                {
                    AddStat(stats, sheet.CloseAndSummarize(cancellationToken), progress);
                    sheet.Dispose();
                    part++;
                    rowIndex = 2;
                    sheetName = SeriesName(baseName, part);
                    ReportSheetStarted(stats, sheetName, progress);
                    sheet = OpenSourceQualitySheet(sheetName, part);
                }

                sheet.WriteDataRow(
                    rowIndex,
                    values.Select((value, index) =>
                        sheet.TextCell(
                            rowIndex,
                            checked((uint)index + 1U),
                            value,
                            LegacyReportStyles.ExportDatabaseText)).ToArray());
                rowIndex++;
                ReportIntermediateRows(stats, sheetName, rowIndex - 2, progress);
            }
            AddStat(stats, sheet.CloseAndSummarize(cancellationToken), progress);
            sheet.Dispose();
            sheet = null;
        }
        finally
        {
            sheet?.Dispose();
        }

        ReportSheetWriter OpenSourceQualitySheet(string name, int sheetPart)
        {
            var writer = OpenSheet(
                document,
                sheets,
                name,
                PagedSheetUsedRange(spool.RowCount, sheetPart, checked((uint)headers.Length), _continuationRowLimit),
                columns,
                new ReportSheetOptions(PageMargins: StandardMargins, DefaultRowHeight: LegacyReportStyles.ExportDatabaseRowHeight),
                legacyStyles.Map);
            writer.WriteFixedRow(
                1,
                headers.Select((header, index) =>
                    writer.TextCell(
                        1,
                        checked((uint)index + 1U),
                        header,
                        LegacyReportStyles.ExportDatabaseText)).ToArray());
            return writer;
        }

        static IReadOnlyList<string?> SourceQualityValues(SourceQualityFindingRow row) =>
        [
            row.Category,
            row.SourceRowNumber.ToString(CultureInfo.InvariantCulture),
            row.SourceLabel,
            row.VoucherNumber,
            row.AccountNumber,
            row.GlDate,
            row.Description
        ];
    }

    private async Task EmitCompletenessReportAsync(
        SpreadsheetDocument document,
        Sheets sheets,
        List<SheetStat> stats,
        ReportDocumentContext context,
        bool accountComparisonApplicable,
        WorkbookStyleMap legacyStyles,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        string[] headers =
        [
            "ACCOUNT_NUM_ALL",
            "會計科目名稱_TB",
            "試算表變動金額_TB",
            "傳票金額_JE_SUM",
            "DIFF"
        ];
        using var spool = RawReportSpool.Create(headers);
        // 逐科目比對無法執行時，調節表只留標題列，不把只有 GL 的科目當成差異列出。
        if (accountComparisonApplicable)
        {
            await foreach (var item in StreamCompletenessAccounts(context, cancellationToken)
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                spool.Append(
                [
                    item.AccountNumber,
                    item.AccountName,
                    FormatAmountForAutoFit(item.TbAmountScaled, context.MoneyScale),
                    FormatAmountForAutoFit(item.GlAmountScaled, context.MoneyScale),
                    FormatAmountForAutoFit(item.DiffScaled, context.MoneyScale)
                ]);
            }
        }
        spool.Complete();

        var part = 1;
        uint row = 2;
        var sheetName = SeriesName("V_Report 5", part);
        // V_Report 5 和其他明細不同，寫到 Excel 的列數上限才換頁，不看續頁的列數設定。
        var columnCount = checked((uint)headers.Length);
        ReportSheetWriter? sheet = OpenCompletenessSheet(
            document,
            sheets,
            part,
            PagedSheetUsedRange(spool.RowCount, part, columnCount, ExcelMaxRow),
            headers,
            spool.Widths,
            legacyStyles);
        try
        {
            uint[] columnStyles =
            [
                LegacyReportStyles.ExportDatabaseText,
                LegacyReportStyles.ExportDatabaseText,
                LegacyReportStyles.ExportDatabaseAmount,
                LegacyReportStyles.ExportDatabaseAmount,
                LegacyReportStyles.ExportDatabaseAmount
            ];
            foreach (var values in spool.ReadRows(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (row > ExcelMaxRow)
                {
                    AddStat(stats, sheet.CloseAndSummarize(cancellationToken), progress);
                    sheet.Dispose();
                    part++;
                    row = 2;
                    sheetName = SeriesName("V_Report 5", part);
                    sheet = OpenCompletenessSheet(
                        document,
                        sheets,
                        part,
                        PagedSheetUsedRange(spool.RowCount, part, columnCount, ExcelMaxRow),
                        headers,
                        spool.Widths,
                        legacyStyles);
                }

                sheet.WriteDataRow(row,
                [
                    sheet.TextCell(row, 1, values[0], columnStyles[0]),
                    sheet.TextCell(row, 2, values[1], columnStyles[1]),
                    sheet.NumberCell(row, 3, ParseAutoFitAmount(values[2]), columnStyles[2]),
                    sheet.NumberCell(row, 4, ParseAutoFitAmount(values[3]), columnStyles[3]),
                    sheet.NumberCell(row, 5, ParseAutoFitAmount(values[4]), columnStyles[4])
                ]);
                row++;
                ReportIntermediateRows(stats, sheetName, (long)row - 2, progress);
            }

            AddStat(stats, sheet.CloseAndSummarize(cancellationToken), progress);
            sheet.Dispose();
            sheet = null;
        }
        finally
        {
            sheet?.Dispose();
        }
    }

    /// <summary>
    /// 全科目表用一個查詢依序讀完，各科目的 GL 與 TB 彙總只算一次。逐頁讀的每一頁都要重算全部科目，科目多時匯出很慢。
    /// 讀出的科目與順序和逐頁讀完相同。
    /// </summary>
    private IAsyncEnumerable<CompletenessDiffAccount> StreamCompletenessAccounts(
        ReportDocumentContext context,
        CancellationToken cancellationToken) =>
        completenessAccounts.StreamAsync(context.ProjectId, cancellationToken);

    /// <summary>差異表用一個查詢依序讀完，做法和 <see cref="StreamCompletenessAccounts"/> 相同。</summary>
    private IAsyncEnumerable<CompletenessDiffAccount> StreamCompletenessDifferences(
        ReportDocumentContext context,
        CancellationToken cancellationToken) =>
        completenessDiffs.StreamAsync(context.ProjectId, cancellationToken);

    private static string FormatAmountForAutoFit(long scaled, int moneyScale) =>
        Display(scaled, moneyScale).ToString(
            "#,##0.0000;-#,##0.0000",
            CultureInfo.InvariantCulture);

    private static decimal ParseAutoFitAmount(string? value) =>
        decimal.Parse(
            value ?? throw new InvalidDataException(
                "Completeness report spool is missing an amount."),
            NumberStyles.Number,
            CultureInfo.InvariantCulture);

    private static ReportSheetWriter OpenCompletenessSheet(
        SpreadsheetDocument document,
        Sheets sheets,
        int part,
        SheetUsedRange usedRange,
        IReadOnlyList<string> headers,
        IReadOnlyList<double> widths,
        WorkbookStyleMap legacyStyles)
    {
        if (headers.Count != widths.Count)
        {
            throw new InvalidDataException(
                $"Completeness report width count {widths.Count} "
                + $"does not match header count {headers.Count}.");
        }

        var sheet = OpenSheet(document, sheets, SeriesName("V_Report 5", part), usedRange,
            LegacyAutoFitColumns(
                widths,
                RawSheetAutoFitMode.LegacyFirstTwenty),
            new ReportSheetOptions(
                PageMargins: StandardMargins,
                DefaultRowHeight: LegacyReportStyles.ExportDatabaseRowHeight),
            legacyStyles.Map);
        uint[] headerStyles =
        [
            LegacyReportStyles.ExportDatabaseText,
            LegacyReportStyles.ExportDatabaseText,
            LegacyReportStyles.ExportDatabaseAmount,
            LegacyReportStyles.ExportDatabaseAmount,
            LegacyReportStyles.ExportDatabaseAmount
        ];
        sheet.WriteFixedRow(1, headers.Select((header, index) =>
                sheet.TextCell(1, checked((uint)index + 1U), header, headerStyles[index]))
            .ToArray());
        return sheet;
    }

    private async Task EmitUnbalancedGlReportAsync(
        SpreadsheetDocument document,
        Sheets sheets,
        List<SheetStat> stats,
        ReportDocumentContext context,
        CommittedMapping glMapping,
        WorkbookStyleMap legacyStyles,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        // 照舊版，V_Report 6 逐筆列出所有不平傳票的完整原始 GL 分錄，不把每張傳票彙總成一列。
        // 分頁查詢的每一頁都要重新彙總全部傳票的借貸。這裡用一個查詢讀完全部 entry_id，哪些傳票不平只算一次，
        // 讀出的分錄與順序和逐頁讀完相同。
        var entryIds = new BufferedEntryIds(ct =>
            unbalancedGlEntries.StreamEntryIdsAsync(context.ProjectId, ct));
        await EmitRawPagedSheetsAsync(
            document,
            sheets,
            stats,
            context.ProjectId,
            glMapping,
            "V_Report 6",
            entryIds.ReadPageAsync,
            entryId => entryId,
            legacyStyles,
            RawSheetAutoFitMode.LegacyFirstTwenty,
            cancellationToken,
            progress);
    }
}
