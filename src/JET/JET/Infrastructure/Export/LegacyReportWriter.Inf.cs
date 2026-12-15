using System.Globalization;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using JET.AuditCore;
using JET.Domain;

namespace JET.Infrastructure;

internal sealed partial class LegacyReportWriter
{
    private const int InfReportSampleSize = InfSampling.DefaultSampleSize;

    // INF 固定範本的樣本列從第 53 列到第 111 列，剛好放預設的 59 筆樣本。樣本更多時照第 111 列往下加列。
    private const uint InfTemplateLastSampleRow = 111;
    private const string InfMainSheet = "INF Testing 可靠性測試";
    private const string InfAllFieldsSheet = "可靠性樣本_所有欄位";

    // 主表的表格從第 49 列開始，第 49 到 52 列是表頭，欄名寫在第 51 列，樣本從第 53 列開始。
    // 範本的 L 欄是最後一個攸關資料元素欄，M 到 S 欄是測試結果 A 到 G，T 欄是說明。
    // 配對時勾選的攸關資料元素從 M 欄起插入，測試結果與說明欄跟著往右移。
    private const uint InfTableFirstRow = 49;
    private const uint InfHeaderNameRow = 51;
    private const uint InfHeaderLastRow = 52;
    private const uint InfFirstSampleRow = 53;
    private const uint InfAmountColumn = 6;
    private const uint InfGlDateColumn = 7;
    private const uint InfLastTemplateRdeColumn = 12;
    private const uint InfNoteColumn = 20;

    // INF 固定範本的 0 號樣式是新細明體 12 點、垂直置中、沒有框線與底色、不是粗體，鎖定設定用 Excel 的預設值。
    // 「可靠性樣本_所有欄位」的表頭、資料與欄樣式都以它為底。來源欄位需要數字格式時，
    // 只在樣式表最後面追加一個只差數字格式的新樣式。
    private const uint InfAllFieldsBaseStyle = 0;

    // 舊版 JET 只在配對後資料表的欄位定義是文字型態，而且那個欄位確實對應到 INF 主表的某一欄時，
    // 才替那一欄的樣本列套文字格式。
    private static readonly WorkbookStylePatch InfCharacterNumberFormat =
        new(NumberFormatCode: "@");

    private static readonly IReadOnlyDictionary<string, uint> InfMainColumnsByTargetField =
        new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            [InfFieldName(JetFieldCatalog.GlVoucherNumber)] = 2,
            [InfFieldName(JetFieldCatalog.GlAccountNumber)] = 3,
            [InfFieldName(JetFieldCatalog.GlAccountName)] = 4,
            [InfFieldName(JetFieldCatalog.GlAmount)] = InfAmountColumn,
            [InfFieldName(JetFieldCatalog.GlDate)] = InfGlDateColumn,
            [InfFieldName(JetFieldCatalog.GlApprovalDate)] = 8,
            [InfFieldName(JetFieldCatalog.GlCreatedBy)] = 9,
            [InfFieldName(JetFieldCatalog.GlSourceModule)] = 10,
            [InfFieldName(JetFieldCatalog.GlDescription)] = 11,
            [InfFieldName(JetFieldCatalog.GlApprovedBy)] = InfLastTemplateRdeColumn
        };

    private static string InfFieldName(string identity) =>
        JetFieldCatalog.FindGlFieldBySemanticIdentity(identity)?.LegacyFieldName
        ?? throw new InvalidOperationException($"Missing INF field name for {identity}.");

    Task<ExportStats> IInfReportWriter.WriteAsync(
        Stream output,
        InfReportContext context,
        ReportWorkbookMetadata workbookMetadata,
        IReadOnlyList<GlRdeFieldMetadata> customFields,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress) =>
        WriteInfCoreAsync(
            output,
            context,
            workbookMetadata,
            ReportWorkbookMetadataInvariant.ValidateCustomFields(workbookMetadata, customFields),
            cancellationToken,
            progress);

    private async Task<ExportStats> WriteInfCoreAsync(
        Stream output,
        InfReportContext context,
        ReportWorkbookMetadata workbookMetadata,
        IReadOnlyList<GlRdeFieldMetadata> customFields,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        var samples = await ReadInfSamplesAsync(context, cancellationToken).ConfigureAwait(false);
        var batch = await imports.GetLatestBatchAsync(
            context.Project.ProjectId,
            DatasetKind.Gl,
            cancellationToken).ConfigureAwait(false);
        var columns = batch?.Columns ?? Array.Empty<string>();
        if (columns.Count == 0 || samples.Any(row => row.EntryId <= 0))
        {
            throw MissingRawGlSource();
        }

        // 原始欄位與攸關資料元素一次最多讀一批。樣本比一批多時分批讀完再合起來。
        var sampleEntryIds = samples.Select(row => row.EntryId).ToArray();
        var raw = new Dictionary<long, string>(sampleEntryIds.Length);
        foreach (var batchEntryIds in sampleEntryIds.Chunk(PageRequest.MaxPageSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batchRaw = await rawRows.FetchJsonByEntryIdsAsync(
                context.Project.ProjectId,
                batchEntryIds,
                cancellationToken).ConfigureAwait(false);
            foreach (var (entryId, rowJson) in batchRaw)
            {
                raw[entryId] = rowJson;
            }
        }
        EnsureRawRowsComplete(sampleEntryIds, raw);
        var glMapping = await mappings.FindAsync(
            context.Project.ProjectId,
            DatasetKind.Gl,
            cancellationToken).ConfigureAwait(false);
        IReadOnlyList<FieldInfo> targetDefinitions =
            _fieldInfoFactsPort is null
                ? []
                : await _fieldInfoFactsPort.ReadAsync(
                    context.Project.ProjectId,
                    DatasetKind.Gl,
                    FieldInfoScope.Target,
                    cancellationToken).ConfigureAwait(false);
        IReadOnlyList<FieldInfo> sourceDefinitions =
            _fieldInfoFactsPort is null
                ? []
                : await _fieldInfoFactsPort.ReadAsync(
                    context.Project.ProjectId,
                    DatasetKind.Gl,
                    FieldInfoScope.Source,
                    cancellationToken).ConfigureAwait(false);
        var textColumns = InfTextColumns(targetDefinitions, glMapping);
        var headerNames = SourceHeaderNames(columns, targetDefinitions, workbookMetadata.GlMapping);
        var templateSamples = BuildInfTemplateSamples(samples, raw, glMapping);
        var rdeValues = new Dictionary<long, IReadOnlyDictionary<string, string?>>(sampleEntryIds.Length);
        foreach (var batchEntryIds in sampleEntryIds.Chunk(PageRequest.MaxPageSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batchRde = await ReadReportRdeValuesAsync(
                context.Project.ProjectId,
                batchEntryIds,
                workbookMetadata.GlMapping.GlOptions?.RdeFields ?? customFields,
                customFields,
                context.Project.MoneyScale,
                cancellationToken).ConfigureAwait(false);
            foreach (var (entryId, values) in batchRde)
            {
                rdeValues[entryId] = values;
            }
        }

        return await ReportTemplatePackage.FillDirectAsync(
            _templates,
            ReportTemplateCatalog.Inf,
            output,
            [InfMainSheet, InfAllFieldsSheet],
            (editor, ct) => FillInfTemplate(
                editor,
                context,
                columns,
                headerNames,
                samples,
                templateSamples,
                textColumns,
                sourceDefinitions,
                raw,
                customFields,
                rdeValues,
                workbookMetadata,
                ct,
                progress),
            cancellationToken,
            FormalWorkbookLayout.AsWritten).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<InfSampleRow>> ReadInfSamplesAsync(
        InfReportContext context,
        CancellationToken cancellationToken)
    {
        // 先依穩定鍵讀完實際樣本，再照報告的順序排。
        var samples = new List<InfSampleRow>(InfReportSampleSize);
        await foreach (var sample in infSamples.StreamAsync(
                               context.Project.ProjectId,
                               context.ResultId,
                               cancellationToken)
                           .WithCancellation(cancellationToken)
                           .ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            samples.Add(sample);
        }

        var ordered = ResultPageSorting.InfSampleReportOrder(samples);
        return ordered;
    }

    private static IReadOnlyList<SheetStat> FillInfTemplate(
        DirectTemplateWorkbookEditor editor,
        InfReportContext context,
        IReadOnlyList<string> columns,
        IReadOnlyList<string> headerNames,
        IReadOnlyList<InfSampleRow> samples,
        IReadOnlyList<InfTemplateSample> templateSamples,
        IReadOnlySet<uint> textColumns,
        IReadOnlyList<FieldInfo> sourceDefinitions,
        IReadOnlyDictionary<long, string> raw,
        IReadOnlyList<GlRdeFieldMetadata> customFields,
        IReadOnlyDictionary<long, IReadOnlyDictionary<string, string?>> rdeValues,
        ReportWorkbookMetadata workbookMetadata,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress)
    {
        var stats = new List<SheetStat>(2);
        // 舊版只在配對了傳票核准人員時把 L51 改成「傳票核准人員」。
        // 沒配對時保留範本原字。
        var approverMapped = workbookMetadata.GlMapping.Mapping.TryGetValue(
                GlMappingKeys.ApprovedBy,
                out var approverSource)
            && !string.IsNullOrWhiteSpace(approverSource);
        var rdeColumns = InfRdeColumns(customFields, workbookMetadata.GlMapping.GlOptions?.RdeFields);
        editor.RewriteWorksheetPart(
            InfMainSheet,
            (part, ct) => FillInfMainWorksheet(
                part,
                editor.StylePatcher,
                context,
                templateSamples,
                textColumns,
                approverMapped,
                rdeColumns,
                rdeValues,
                ct),
            cancellationToken);
        AddStat(stats, new SheetStat(InfMainSheet, samples.Count), progress);

        editor.RewriteEmptyWorksheet(
            InfAllFieldsSheet,
            (part, ct) =>
            {
                var stat = EmitInfAllFields(
                    part,
                    editor.StylePatcher,
                    columns,
                    headerNames,
                    samples,
                    sourceDefinitions,
                    raw,
                    rdeColumns,
                    rdeValues,
                    ct);
                AddStat(stats, stat, progress);
            },
            cancellationToken);
        ReportWorkbookMetadataWorksheet.Append(editor.Document, workbookMetadata, cancellationToken);
        return stats;
    }

    /// <summary>主表 L 欄後面的攸關資料元素欄。順序和欄名都和「可靠性樣本_所有欄位」相同，欄名照舊版加 _JE。</summary>
    private static IReadOnlyList<InfRdeColumn> InfRdeColumns(
        IReadOnlyList<GlRdeFieldMetadata> customFields,
        IReadOnlyList<GlRdeFieldMetadata>? registryFields)
    {
        var headers = GlRdeOutputNames.For(customFields, registryFields);
        return customFields
            .Select((field, index) => new InfRdeColumn(
                field.FieldId, headers[index], field.ValueType, InfLastTemplateRdeColumn + 1 + (uint)index))
            .ToArray();
    }

    private sealed record InfRdeColumn(string FieldId, string Header, string ValueType, uint MainColumn);

    private static uint InfLastRdeColumn(IReadOnlyList<InfRdeColumn> columns) =>
        columns.Count == 0 ? InfLastTemplateRdeColumn : columns[^1].MainColumn;

    private static IReadOnlyCollection<string> InfMainMutableCells(
        int rowCount,
        bool approverMapped,
        IReadOnlyList<InfRdeColumn> rdeColumns)
    {
        var lastColumn = InfLastRdeColumn(rdeColumns);
        var result = new List<string>(4 + rdeColumns.Count + (int)(lastColumn - 1) * rowCount)
        {
            "A1",
            "A2",
            "A4"
        };
        if (approverMapped)
        {
            result.Add("L51");
        }
        foreach (var field in rdeColumns)
        {
            result.Add(ReportSheetWriter.Reference(field.MainColumn, InfHeaderNameRow));
        }
        for (var row = InfFirstSampleRow; row < InfFirstSampleRow + (uint)rowCount; row++)
        {
            for (var column = 2U; column <= lastColumn; column++)
            {
                result.Add(ReportSheetWriter.Reference(column, row));
            }
        }
        return result;
    }

    private static void FillInfMainCells(
        DirectTemplateCellEditor cells,
        InfReportContext context,
        IReadOnlyList<InfTemplateSample> samples,
        IReadOnlySet<uint> textColumns,
        bool approverMapped,
        IReadOnlyList<InfRdeColumn> rdeColumns,
        IReadOnlyDictionary<long, IReadOnlyDictionary<string, string?>> rdeValues,
        CancellationToken cancellationToken)
    {
        var lastColumn = InfLastRdeColumn(rdeColumns);
        cells.SetText("A1", $"公司名稱 [{context.Project.CompanyName}]");
        cells.SetText(
            "A2",
            $"財務報表期間 [{context.Project.PeriodStart} ~ {context.Project.PeriodEnd}]");
        // 範本原句後接上這批樣本實際使用的隨機種子序號，格式照範本 A4。
        cells.SetText("A4", InfSampling.SampleSeedSentence(context.SampleSeed));
        if (approverMapped)
        {
            cells.SetText("L51", "傳票核准人員");
        }
        foreach (var field in rdeColumns)
        {
            cells.SetText(ReportSheetWriter.Reference(field.MainColumn, InfHeaderNameRow), field.Header);
        }

        for (var index = 0; index < Math.Max(InfReportSampleSize, samples.Count); index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = (uint)index + InfFirstSampleRow;
            if (index >= samples.Count)
            {
                for (var column = 2U; column <= lastColumn; column++)
                {
                    cells.Clear(ReportSheetWriter.Reference(column, row));
                }
                continue;
            }

            var templateSample = samples[index];
            var sample = templateSample.Row;
            WorkbookStylePatch? CharacterFormat(uint column) =>
                textColumns.Contains(column) ? InfCharacterNumberFormat : null;
            cells.SetText(
                ReportSheetWriter.Reference(2, row),
                sample.VoucherNumber,
                CharacterFormat(2));
            cells.SetText(
                ReportSheetWriter.Reference(3, row),
                sample.AccountNumber,
                CharacterFormat(3));
            cells.SetText(
                ReportSheetWriter.Reference(4, row),
                sample.AccountName,
                CharacterFormat(4));
            cells.SetText(
                ReportSheetWriter.Reference(5, row),
                templateSample.Direction,
                CharacterFormat(5));
            cells.SetNumber(
                ReportSheetWriter.Reference(6, row),
                Display(sample.DebitScaled - sample.CreditScaled, context.Project.MoneyScale),
                CharacterFormat(6));
            cells.SetText(
                ReportSheetWriter.Reference(7, row),
                sample.GlDate,
                CharacterFormat(7));
            cells.SetText(
                ReportSheetWriter.Reference(8, row),
                sample.ApprovalDate,
                CharacterFormat(8));
            cells.SetText(
                ReportSheetWriter.Reference(9, row),
                sample.CreatedBy,
                CharacterFormat(9));
            cells.SetText(
                ReportSheetWriter.Reference(10, row),
                templateSample.SourceModule,
                CharacterFormat(10));
            cells.SetText(
                ReportSheetWriter.Reference(11, row),
                sample.Description,
                CharacterFormat(11));
            cells.SetText(
                ReportSheetWriter.Reference(12, row),
                sample.ApprovedBy,
                CharacterFormat(12));

            var sampleRde = rdeValues[sample.EntryId];
            foreach (var rde in rdeColumns)
            {
                var reference = ReportSheetWriter.Reference(rde.MainColumn, row);
                var value = sampleRde[rde.FieldId];
                // 金額和 F 欄一樣寫成數值。日期和 G、H 欄一樣寫成 yyyy-MM-dd 的文字，文字照原樣寫。
                if (value is not null && rde.ValueType == RdeFieldValueTypeNames.Amount)
                {
                    cells.SetNumber(reference, ParseInfRdeAmount(value));
                }
                else
                {
                    cells.SetText(reference, value);
                }
            }
        }
    }

    // 攸關資料元素的金額已經換成不帶千分位的十進位文字，例如 -1234.5。
    private static decimal ParseInfRdeAmount(string value) => decimal.Parse(
        value,
        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
        CultureInfo.InvariantCulture);

    private static void FillInfMainWorksheet(
        WorksheetPart part,
        WorkbookStylePatcher stylePatcher,
        InfReportContext context,
        IReadOnlyList<InfTemplateSample> samples,
        IReadOnlySet<uint> textColumns,
        bool approverMapped,
        IReadOnlyList<InfRdeColumn> rdeColumns,
        IReadOnlyDictionary<long, IReadOnlyDictionary<string, string?>> rdeValues,
        CancellationToken cancellationToken)
    {
        var worksheet = part.RequiredWorksheet();
        var rowCount = Math.Max(InfReportSampleSize, samples.Count);
        var sheetData = worksheet.GetFirstChild<SheetData>()!;
        var prototype = sheetData.Elements<Row>().Single(row => row.RowIndex?.Value == InfTemplateLastSampleRow);
        var lastSampleRow = checked(52U + (uint)rowCount);
        for (var rowIndex = InfTemplateLastSampleRow + 1; rowIndex <= lastSampleRow; rowIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = (Row)prototype.CloneNode(true);
            row.RowIndex = rowIndex;
            foreach (var cell in row.Elements<Cell>())
            {
                var column = new string(cell.CellReference!.Value!.TakeWhile(char.IsLetter).ToArray());
                cell.CellReference = column + rowIndex.ToString(CultureInfo.InvariantCulture);
                cell.RemoveAllChildren();
                // A 欄寫序號。其他欄是只留範本樣式的空白格，沒有值就不寫儲存格型別。
                if (column == "A")
                {
                    ExcelText.SetVerbatimText(cell, $"{rowIndex - 52}.", part);
                }
                else
                {
                    cell.DataType = null;
                }
            }
            sheetData.Append(row);
        }
        if (lastSampleRow > InfTemplateLastSampleRow)
        {
            foreach (var validation in worksheet.Descendants<DataValidation>())
            {
                if (validation.SequenceOfReferences is { InnerText: { } sqref } references)
                {
                    references.InnerText = ReportSheetWriter.ExtendSqref(sqref, InfTemplateLastSampleRow, lastSampleRow);
                }
            }
        }
        // 樣本列都加好之後才插入攸關資料元素欄，加出來的列也會有新欄。
        InsertInfRdeColumns(worksheet, rdeColumns);
        var noteColumn = InfNoteColumn + (uint)rdeColumns.Count;
        if (worksheet.GetFirstChild<SheetDimension>() is { } dimension)
            dimension.Reference = "A1:" + ReportSheetWriter.Reference(noteColumn, lastSampleRow);
        // 範本裡 F51 是不換行的表頭樣式。K 欄的表頭改用 F51 的樣式，K 欄每一列的摘要改用同一列 L 欄的不換行樣式，
        // 這樣欄寬照量出來的寬度決定，Excel 不會把文字換行。
        // 這一步要在套用舊版 JET 的文字格式之前做：之後才複製樣式的話，會把已經套上的 "@" 格式蓋掉。
        // 每一列都要查兩個格子。這張表的格子先依位置整理一次，不必每一列都把整張表再找一遍。
        var cellsByReference = worksheet.Descendants<Cell>()
            .Where(cell => cell.CellReference?.Value is not null)
            .ToDictionary(
                cell => cell.CellReference!.Value!,
                StringComparer.OrdinalIgnoreCase);
        SetExactCellStyleFromPrototype(cellsByReference, "K51", "F51");
        for (var row = 53U; row <= 52U + rowCount; row++)
        {
            SetExactCellStyleFromPrototype(
                cellsByReference,
                ReportSheetWriter.Reference(11, row),
                ReportSheetWriter.Reference(12, row));
        }

        var cells = new DirectTemplateCellEditor(
            worksheet,
            InfMainMutableCells(rowCount, approverMapped, rdeColumns),
            stylePatcher);
        FillInfMainCells(
            cells,
            context,
            samples,
            textColumns,
            approverMapped,
            rdeColumns,
            rdeValues,
            cancellationToken);
        cells.EnsureAllAllowedCellsWereEdited();

        var displayWidths = MeasureInfMainColumns(
            context,
            samples,
            cancellationToken);
        for (var index = 0; index < displayWidths.Count; index++)
        {
            EnsureMinimumColumnWidth(
                worksheet,
                checked((uint)index + 2),
                displayWidths[index]);
        }

        var rdeWidths = MeasureInfRdeColumns(rdeColumns, samples, rdeValues, cancellationToken);
        for (var index = 0; index < rdeWidths.Count; index++)
        {
            EnsureMinimumColumnWidth(
                worksheet,
                rdeColumns[index].MainColumn,
                rdeWidths[index]);
        }

        // 固定範本的 T51 顯示時會被切掉，所以說明欄改用 M 欄的寬度。有攸關資料元素欄時，說明欄已經往右移。
        SetExactColumnWidth(worksheet, noteColumn, 22.453125D);
        ExcelText.SaveWorksheet(part);
    }

    /// <summary>
    /// 在 L 欄後面插入攸關資料元素欄。只移動第 49 列起的表格，上方的說明區不動。
    /// 表格裡 M 欄起的格子、合併範圍與下拉選單往右移，M 欄起的欄寬定義也整段往右移，新欄照 L 欄的欄寬。
    /// </summary>
    private static void InsertInfRdeColumns(Worksheet worksheet, IReadOnlyList<InfRdeColumn> rdeColumns)
    {
        if (rdeColumns.Count == 0)
        {
            return;
        }

        var added = checked((uint)rdeColumns.Count);
        var sheetData = worksheet.GetFirstChild<SheetData>()
            ?? throw new InvalidDataException("INF template worksheet has no sheetData element.");
        foreach (var row in sheetData.Elements<Row>())
        {
            var rowIndex = row.RowIndex?.Value
                ?? throw new InvalidDataException("INF template row has no row index.");
            if (rowIndex >= InfTableFirstRow)
            {
                InsertInfRdeCells(row, rowIndex, rdeColumns);
            }
        }
        ShiftInfMergedCells(worksheet, rdeColumns);
        ShiftInfDataValidations(worksheet, added);
        ShiftInfColumnDefinitions(worksheet, rdeColumns);
    }

    /// <summary>
    /// 一列裡 L 欄後面的格子往右移，空出來的位置放新欄的空白格。表頭的新格子用同一列 L 欄的樣式。
    /// 樣本列的金額用 F 欄、日期用 G 欄、文字用 L 欄的樣式，和同一張表既有的金額、日期與文字欄一致。
    /// </summary>
    private static void InsertInfRdeCells(Row row, uint rowIndex, IReadOnlyList<InfRdeColumn> rdeColumns)
    {
        var added = (uint)rdeColumns.Count;
        var cellsByColumn = new Dictionary<uint, Cell>();
        foreach (var cell in row.Elements<Cell>())
        {
            var (_, column) = SheetUsedRange.ParseCellReference(cell.CellReference?.Value);
            cellsByColumn[column] = cell;
            if (column > InfLastTemplateRdeColumn)
            {
                cell.CellReference = ReportSheetWriter.Reference(column + added, rowIndex);
            }
        }

        Cell Prototype(uint column) => cellsByColumn.TryGetValue(column, out var cell)
            ? cell
            : throw new InvalidDataException(
                $"INF template row {rowIndex} has no cell in column {column} to copy the style from.");

        var anchor = Prototype(InfLastTemplateRdeColumn);
        Cell previous = anchor;
        foreach (var field in rdeColumns)
        {
            var prototype = rowIndex < InfFirstSampleRow
                ? anchor
                : field.ValueType switch
                {
                    RdeFieldValueTypeNames.Amount => Prototype(InfAmountColumn),
                    RdeFieldValueTypeNames.Date => Prototype(InfGlDateColumn),
                    _ => anchor
                };
            var inserted = new Cell
            {
                CellReference = ReportSheetWriter.Reference(field.MainColumn, rowIndex)
            };
            if (prototype.StyleIndex is { } style)
            {
                inserted.StyleIndex = style.Value;
            }
            previous.InsertAfterSelf(inserted);
            previous = inserted;
        }

        // spans 記這一列有格子的欄範圍，給 Excel 讀檔時參考。右端跟著加上新欄數。
        if (row.Spans is { } spans)
        {
            row.Spans = new ListValue<StringValue>(
                spans.Items.Select(span => new StringValue(WidenInfRowSpan(span.Value, added))));
        }
    }

    private static string? WidenInfRowSpan(string? span, uint added)
    {
        var colon = span?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        if (span is null
            || colon < 0
            || !uint.TryParse(span.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var last)
            || last < InfLastTemplateRdeColumn)
        {
            return span;
        }
        return span[..(colon + 1)] + (last + added).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 表格裡 L 欄右邊的合併範圍往右移。「攸關資料元素」與「非財務類型RDE」這兩個結束在 L 欄的表頭延伸到最後一個新欄，
    /// 新欄的第 51、52 列和 L 欄一樣各自合併。
    /// </summary>
    private static void ShiftInfMergedCells(Worksheet worksheet, IReadOnlyList<InfRdeColumn> rdeColumns)
    {
        var added = (uint)rdeColumns.Count;
        var merges = worksheet.GetFirstChild<MergeCells>()
            ?? throw new InvalidDataException("INF template worksheet has no merged cells.");
        foreach (var merge in merges.Elements<MergeCell>())
        {
            var (firstColumn, firstRow, lastColumn, lastRow) = ParseInfRange(merge.Reference?.Value);
            if (firstRow < InfTableFirstRow)
            {
                continue;
            }
            if (firstColumn > InfLastTemplateRdeColumn)
            {
                merge.Reference = InfRange(firstColumn + added, firstRow, lastColumn + added, lastRow);
            }
            else if (lastColumn > InfLastTemplateRdeColumn)
            {
                throw new InvalidDataException(
                    $"INF template merged range {merge.Reference?.Value} crosses the column L boundary.");
            }
            else if (lastColumn == InfLastTemplateRdeColumn && firstColumn < InfLastTemplateRdeColumn)
            {
                merge.Reference = InfRange(firstColumn, firstRow, lastColumn + added, lastRow);
            }
        }
        foreach (var field in rdeColumns)
        {
            merges.Append(new MergeCell
            {
                Reference = InfRange(field.MainColumn, InfHeaderNameRow, field.MainColumn, InfHeaderLastRow)
            });
        }
        merges.Count = (uint)merges.Elements<MergeCell>().Count();
    }

    /// <summary>測試結果的下拉選單跟著測試結果欄往右移，上方說明區的選單留在原位。</summary>
    private static void ShiftInfDataValidations(Worksheet worksheet, uint added)
    {
        foreach (var validation in worksheet.Descendants<DataValidation>())
        {
            if (validation.SequenceOfReferences is not { InnerText: { } sqref } references)
            {
                continue;
            }
            references.InnerText = string.Join(' ', sqref
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(range =>
                {
                    var (firstColumn, firstRow, lastColumn, lastRow) = ParseInfRange(range);
                    return firstRow >= InfTableFirstRow && firstColumn > InfLastTemplateRdeColumn
                        ? InfRange(firstColumn + added, firstRow, lastColumn + added, lastRow)
                        : range;
                }));
        }
    }

    /// <summary>
    /// M 欄起的欄寬定義往右移，最後一段仍然結束在工作表的最右邊。新欄照 L 欄的定義，之後再依內容放寬。
    /// 範本的 L 欄必須有只涵蓋它自己的定義。
    /// </summary>
    private static void ShiftInfColumnDefinitions(Worksheet worksheet, IReadOnlyList<InfRdeColumn> rdeColumns)
    {
        var added = (uint)rdeColumns.Count;
        var columns = worksheet.GetFirstChild<Columns>()
            ?? throw new InvalidDataException("INF template worksheet has no column definitions.");
        Column? rdeTemplate = null;
        foreach (var definition in columns.Elements<Column>().ToArray())
        {
            var min = definition.Min?.Value ?? 0U;
            var max = definition.Max?.Value ?? 0U;
            if (min == InfLastTemplateRdeColumn && max == InfLastTemplateRdeColumn)
            {
                rdeTemplate = definition;
            }
            else if (min <= InfLastTemplateRdeColumn && max >= InfLastTemplateRdeColumn)
            {
                throw new InvalidDataException("INF template column L must have its own column definition.");
            }
            else if (min > InfLastTemplateRdeColumn)
            {
                if (min + added > ExcelWorksheetConstraints.MaxColumns)
                {
                    definition.Remove();
                    continue;
                }
                definition.Min = min + added;
                definition.Max = Math.Min(max + added, ExcelWorksheetConstraints.MaxColumns);
            }
        }
        if (rdeTemplate is null)
        {
            throw new InvalidDataException("INF template column L must have its own column definition.");
        }

        var previous = rdeTemplate;
        foreach (var field in rdeColumns)
        {
            var inserted = (Column)rdeTemplate.CloneNode(true);
            inserted.Min = field.MainColumn;
            inserted.Max = field.MainColumn;
            previous.InsertAfterSelf(inserted);
            previous = inserted;
        }
    }

    /// <summary>A1 或 A1:B2 寫法的範圍。</summary>
    private static (uint FirstColumn, uint FirstRow, uint LastColumn, uint LastRow) ParseInfRange(string? range)
    {
        if (string.IsNullOrEmpty(range))
        {
            throw new InvalidDataException("INF template range has no reference.");
        }
        var colon = range.IndexOf(':', StringComparison.Ordinal);
        var (firstRow, firstColumn) = SheetUsedRange.ParseCellReference(colon < 0 ? range : range[..colon]);
        var (lastRow, lastColumn) = colon < 0
            ? (firstRow, firstColumn)
            : SheetUsedRange.ParseCellReference(range[(colon + 1)..]);
        return (firstColumn, firstRow, lastColumn, lastRow);
    }

    private static string InfRange(uint firstColumn, uint firstRow, uint lastColumn, uint lastRow) =>
        firstColumn == lastColumn && firstRow == lastRow
            ? ReportSheetWriter.Reference(firstColumn, firstRow)
            : ReportSheetWriter.Reference(firstColumn, firstRow) + ":" + ReportSheetWriter.Reference(lastColumn, lastRow);

    private static IReadOnlyList<double> MeasureInfRdeColumns(
        IReadOnlyList<InfRdeColumn> rdeColumns,
        IReadOnlyList<InfTemplateSample> samples,
        IReadOnlyDictionary<long, IReadOnlyDictionary<string, string?>> rdeValues,
        CancellationToken cancellationToken)
    {
        if (rdeColumns.Count == 0)
        {
            return [];
        }

        var widths = new ExcelDisplayWidthTracker(rdeColumns.Select(column => column.Header).ToArray());
        foreach (var templateSample in samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var values = rdeValues[templateSample.Row.EntryId];
            widths.Observe(rdeColumns
                .Select(column => values[column.FieldId] is { } value
                                  && column.ValueType == RdeFieldValueTypeNames.Amount
                    // 金額欄照 F 欄的格式顯示兩位小數。
                    ? ParseInfRdeAmount(value).ToString("0.00", CultureInfo.InvariantCulture)
                    : values[column.FieldId])
                .ToArray());
        }
        return widths.Widths;
    }

    private static IReadOnlySet<uint> InfTextColumns(
        IReadOnlyList<FieldInfo> targetDefinitions,
        CommittedMapping? glMapping)
    {
        var result = new HashSet<uint>();
        string? directionField = null;
        glMapping?.Mapping.TryGetValue(GlMappingKeys.DrCr, out directionField);
        foreach (var definition in targetDefinitions)
        {
            if (definition.Kind != LegacyFieldKind.Text)
            {
                continue;
            }
            if (InfMainColumnsByTargetField.TryGetValue(
                    definition.FieldName,
                    out var column))
            {
                result.Add(column);
            }
            else if (!string.IsNullOrWhiteSpace(directionField)
                     && string.Equals(
                         definition.FieldName,
                         directionField,
                         StringComparison.Ordinal))
            {
                result.Add(5);
            }
        }
        return result;
    }

    private static IReadOnlyList<double> MeasureInfMainColumns(
        InfReportContext context,
        IReadOnlyList<InfTemplateSample> samples,
        CancellationToken cancellationToken)
    {
        var widths = new ExcelDisplayWidthTracker(
        [
            "傳票號碼",
            "會計科目編號",
            "會計科目名稱",
            "借貸方向",
            "傳票金額",
            "總帳日期",
            "傳票核准日",
            "分錄編製人員",
            "分錄來源模組",
            "傳票摘要",
            "傳票核准人員"
        ]);
        foreach (var templateSample in samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sample = templateSample.Row;
            var displayedAmount = Display(
                    sample.DebitScaled - sample.CreditScaled,
                    context.Project.MoneyScale)
                .ToString("0.00", CultureInfo.InvariantCulture);
            widths.Observe(
            [
                sample.VoucherNumber,
                sample.AccountNumber,
                sample.AccountName,
                templateSample.Direction,
                displayedAmount,
                sample.GlDate,
                sample.ApprovalDate,
                sample.CreatedBy,
                templateSample.SourceModule,
                sample.Description,
                sample.ApprovedBy
            ]);
        }
        return widths.Widths;
    }

    private static void SetExactCellStyleFromPrototype(
        IReadOnlyDictionary<string, Cell> cells,
        string targetReference,
        string prototypeReference)
    {
        if (!cells.TryGetValue(targetReference, out var target)
            || !cells.TryGetValue(prototypeReference, out var prototype)
            || prototype.StyleIndex is null)
        {
            throw new InvalidDataException(
                $"INF template requires cells {targetReference} and {prototypeReference} with a style prototype.");
        }
        target.StyleIndex = prototype.StyleIndex.Value;
    }

    private static void SetExactColumnWidth(Worksheet worksheet, uint columnIndex, double width)
    {
        var columns = worksheet.GetFirstChild<Columns>()
            ?? throw new InvalidDataException("INF template worksheet has no column definitions.");
        var matching = columns.Elements<Column>()
            .Where(column => column.Min?.Value <= columnIndex && column.Max?.Value >= columnIndex)
            .ToArray();
        if (matching.Length != 1)
        {
            throw new InvalidDataException(
                $"INF template column {columnIndex} must have exactly one width prototype.");
        }

        var target = matching[0];
        var originalMin = target.Min!.Value;
        var originalMax = target.Max!.Value;
        if (originalMin < columnIndex)
        {
            var before = (Column)target.CloneNode(true);
            before.Min = originalMin;
            before.Max = columnIndex - 1;
            target.InsertBeforeSelf(before);
        }
        if (originalMax > columnIndex)
        {
            var after = (Column)target.CloneNode(true);
            after.Min = columnIndex + 1;
            after.Max = originalMax;
            target.InsertAfterSelf(after);
        }

        target.Min = columnIndex;
        target.Max = columnIndex;
        target.Width = width;
        target.CustomWidth = true;
    }

    private static void EnsureMinimumColumnWidth(
        Worksheet worksheet,
        uint columnIndex,
        double minimumWidth)
    {
        var columns = worksheet.GetFirstChild<Columns>()
            ?? throw new InvalidDataException("INF template worksheet has no column definitions.");
        var matching = columns.Elements<Column>()
            .Where(column => column.Min?.Value <= columnIndex && column.Max?.Value >= columnIndex)
            .ToArray();
        if (matching.Length != 1)
        {
            throw new InvalidDataException(
                $"INF template column {columnIndex} must have exactly one width prototype.");
        }

        var currentWidth = matching[0].Width?.Value ?? 0D;
        if (currentWidth < minimumWidth)
        {
            SetExactColumnWidth(worksheet, columnIndex, minimumWidth);
        }
    }

    private static IReadOnlyList<InfTemplateSample> BuildInfTemplateSamples(
        IReadOnlyList<InfSampleRow> samples,
        IReadOnlyDictionary<long, string> raw,
        CommittedMapping? glMapping)
    {
        var values = new InfSampleDisplayValues(glMapping);
        var result = new List<InfTemplateSample>(samples.Count);
        foreach (var sample in samples)
        {
            using var document = LocalEngineErrors.ParseStoredObject(raw[sample.EntryId]);
            var (direction, sourceModule) = values.For(document.RootElement, sample);
            result.Add(new InfTemplateSample(sample, direction, sourceModule));
        }
        return result;
    }

    private sealed record InfTemplateSample(
        InfSampleRow Row,
        string? Direction,
        string? SourceModule);

    private static SheetStat EmitInfAllFields(
        WorksheetPart part,
        WorkbookStylePatcher stylePatcher,
        IReadOnlyList<string> columns,
        IReadOnlyList<string> headerNames,
        IReadOnlyList<InfSampleRow> samples,
        IReadOnlyList<FieldInfo> sourceDefinitions,
        IReadOnlyDictionary<long, string> raw,
        IReadOnlyList<InfRdeColumn> rdeColumns,
        IReadOnlyDictionary<long, IReadOnlyDictionary<string, string?>> rdeValues,
        CancellationToken cancellationToken)
    {
        // 來源欄的表頭照其他報告明細的寫法，讀值與比對樣式仍用來源欄名。攸關資料元素的表頭照舊版加 _JE。
        var outputColumns = headerNames.Concat(rdeColumns.Select(field => field.Header)).ToArray();
        var styles = InfAllFieldsStyles(columns, sourceDefinitions, stylePatcher)
            .Concat(Enumerable.Repeat(InfAllFieldsBaseStyle, rdeColumns.Count))
            .ToArray();
        var widths = new ExcelDisplayWidthTracker(outputColumns);
        var projectedRows = new List<IReadOnlyList<string?>>(samples.Count);
        foreach (var sample in samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rawJson = raw[sample.EntryId];
            var values = ParseRawValues(rawJson, columns)
                .Concat(rdeColumns.Select(field => rdeValues[sample.EntryId][field.FieldId]))
                .ToArray();
            widths.Observe(values);
            projectedRows.Add(values);
        }

        // 第 1 列是表頭，下面一列一個樣本，每一列都寫滿每一欄。
        using var sheet = new ReportSheetWriter(
            InfAllFieldsSheet,
            part,
            SheetUsedRange.Table(checked((uint)projectedRows.Count + 1U), checked((uint)outputColumns.Length)),
            widths.Widths.Select((width, index) => new ReportColumn(
                    checked((uint)index + 1),
                    checked((uint)index + 1),
                    width,
                    BestFit: true))
                .ToArray(),
            new ReportSheetOptions(
                PageMargins: StandardMargins,
                // INF 範本內文是 12 點，列高照字級的 1.5 倍。
                DefaultRowHeight: FormalWorkbookTypography.RowHeight(12D)));
        sheet.WriteFixedRow(
            1,
            outputColumns.Select((value, index) =>
                    sheet.TextCell(1, (uint)index + 1, value, styles[index]))
                .ToArray());

        uint row = 2;
        foreach (var values in projectedRows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sheet.WriteDataRow(
                row,
                values.Select((value, index) =>
                        sheet.TextCell(row, (uint)index + 1, value, styles[index]))
                    .ToArray());
            row++;
        }
        return sheet.CloseAndSummarize(cancellationToken);
    }

    private static IReadOnlyList<uint> InfAllFieldsStyles(
        IReadOnlyList<string> columns,
        IReadOnlyList<FieldInfo> sourceDefinitions,
        WorkbookStylePatcher stylePatcher)
    {
        var result = new uint[columns.Count];
        for (var index = 0; index < columns.Count; index++)
        {
            var ordinal = index + 1;
            var definition = sourceDefinitions.FirstOrDefault(item =>
                item.Ordinal == ordinal
                && string.Equals(item.FieldName, columns[index], StringComparison.Ordinal));
            var numberFormat = InfAllFieldsNumberFormat(definition);
            result[index] = numberFormat is null
                ? InfAllFieldsBaseStyle
                : stylePatcher.Patch(
                    InfAllFieldsBaseStyle,
                    new WorkbookStylePatch(NumberFormatCode: numberFormat));
        }
        return result;
    }

    private static string? InfAllFieldsNumberFormat(FieldInfo? definition) =>
        definition?.Kind switch
        {
            LegacyFieldKind.Text => "@",
            LegacyFieldKind.Number when definition.DecimalPlaces is >= 0
                                               and <= WorkingPaperStyles.MaximumDecimalPlaces =>
                "0" + (definition.DecimalPlaces.Value == 0
                    ? string.Empty
                    : "." + new string('0', definition.DecimalPlaces.Value)),
            LegacyFieldKind.Date => "mm-dd-yy",
            LegacyFieldKind.Time => "h:mm:ss",
            _ => null
        };
}
