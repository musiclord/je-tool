using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using JET.Domain;

namespace JET.Infrastructure;

internal sealed record ReportColumn(
    uint Min,
    uint Max,
    double? Width = null,
    bool Hidden = false,
    bool BestFit = false,
    uint? Style = null);

internal sealed record ReportPageMargins(
    double Left,
    double Right,
    double Top,
    double Bottom,
    double Header,
    double Footer);

internal sealed record ReportPageSetup(
    OrientationValues? Orientation = null,
    uint? PaperSize = null,
    uint? Scale = null,
    uint? FitToWidth = null,
    uint? FitToHeight = null);

/// <summary>
/// 報表工作表的顯示與列印設定，只包含範本裡看得到的項目。沒有指定的屬性就不寫進檔案，
/// 範本沒有的設定也不會自行決定一個值。
/// </summary>
internal sealed record ReportSheetOptions(
    bool? ShowGridLines = null,
    uint? ZoomScale = null,
    uint? ZoomScaleNormal = null,
    uint FreezeRows = 0,
    uint FreezeColumns = 0,
    double? DefaultRowHeight = null,
    ReportPageMargins? PageMargins = null,
    ReportPageSetup? PageSetup = null);

/// <summary>
/// 六份報告共用的工作表寫出工具：由上往下一列一列寫，寫過的列不能回頭改。
/// XML 經 <see cref="FormalWorkbookArchive.OpenWorksheetWriter"/> 寫出，寫法和 Excel 存檔時相同。
/// 工作表開頭的 dimension 寫在所有列之前，寫出後不能回頭改，所以呼叫端開頁時就要說出這一頁會寫出的格子範圍；
/// 寫出的格子落在範圍外，或關閉時寫出的範圍和宣告的不同，都是程式算錯了範圍，丟出 <see cref="InvalidOperationException"/>。
/// </summary>
internal sealed class ReportSheetWriter : IDisposable
{
    private readonly string _name;
    private readonly WorksheetPart _part;
    private readonly SpreadsheetXmlWriter _writer;
    private readonly List<string> _merges = [];
    private readonly List<(string Range, string Formula)> _validations = [];
    private readonly ReportSheetOptions? _options;
    private readonly Func<uint, uint> _mapStyle;
    private readonly SheetUsedRange _declaredRange;
    private SheetUsedRange _writtenRange;
    private bool _protect;
    private bool _faulted;
    private bool _disposed;
    private long _dataRows;

    /// <param name="name">工作表名稱，寫進錯誤訊息。</param>
    /// <param name="part">要寫的工作表。</param>
    /// <param name="usedRange">這一頁會寫出的格子範圍，寫成工作表的 dimension；一格都不寫時用 <see cref="SheetUsedRange.Empty"/>。</param>
    /// <param name="columns">欄寬與欄的樣式。</param>
    /// <param name="options">顯示與列印設定。</param>
    /// <param name="mapStyle">把報告的樣式編號換成這份活頁簿的樣式編號。</param>
    public ReportSheetWriter(
        string name,
        WorksheetPart part,
        SheetUsedRange usedRange,
        IReadOnlyList<ReportColumn>? columns = null,
        ReportSheetOptions? options = null,
        Func<uint, uint>? mapStyle = null)
    {
        _name = name;
        _part = part;
        _declaredRange = usedRange;
        _options = options;
        _mapStyle = mapStyle ?? (static style => style);
        _writer = FormalWorkbookArchive.OpenWorksheetWriter(part);
        try
        {
            WriteElementsBeforeRows(columns, options);
        }
        catch
        {
            // 建構失敗時呼叫端拿不到這個寫入器，已經開啟的項目要在這裡放掉。
            ExportResources.ReleaseAll(_writer);
            throw;
        }
    }

    private void WriteElementsBeforeRows(IReadOnlyList<ReportColumn>? columns, ReportSheetOptions? options)
    {
        _writer.WriteStartDocument(standalone: true);
        _writer.WriteStartElement(string.Empty, "worksheet", SpreadsheetXmlWriter.MainNamespace);
        _writer.WriteAttributeString("xmlns", "r", null, SpreadsheetXmlWriter.RelationshipsNamespace);

        new SheetDimension { Reference = _declaredRange.Reference }.WriteTo(_writer);
        WriteSheetView(options);
        if (options?.DefaultRowHeight is { } defaultRowHeight)
        {
            if (!double.IsFinite(defaultRowHeight) || defaultRowHeight <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Default row height must be finite and positive.");
            }
            new SheetFormatProperties
            {
                DefaultRowHeight = defaultRowHeight,
                CustomHeight = true
            }.WriteTo(_writer);
        }

        if (columns is { Count: > 0 })
        {
            var collection = new Columns();
            foreach (var column in columns)
            {
                var element = new Column
                {
                    Min = column.Min,
                    Max = column.Max,
                    Hidden = column.Hidden,
                    BestFit = column.BestFit,
                    Style = column.Style is { } style ? _mapStyle(style) : null
                };
                if (column.Width is { } width)
                {
                    if (!double.IsFinite(width) || width <= 0)
                    {
                        throw new ArgumentOutOfRangeException(nameof(columns), "Column width must be finite and positive.");
                    }
                    element.Width = width;
                    element.CustomWidth = true;
                }
                collection.Append(element);
            }

            collection.WriteTo(_writer);
        }

        _writer.WriteStartElement(string.Empty, "sheetData", SpreadsheetXmlWriter.MainNamespace);
    }

    public void WriteFixedRow(uint rowIndex, IReadOnlyList<Cell> cells, double? height = null) =>
        WriteRowCore(rowIndex, cells, height);

    public void WriteDataRow(uint rowIndex, IReadOnlyList<Cell> cells, double? height = null)
    {
        WriteRowCore(rowIndex, cells, height);
        _dataRows++;
    }

    public void AddMerge(string range) => _merges.Add(range);

    public void AddListValidation(string range, string formula) => _validations.Add((range, formula));

    public void Protect() => _protect = true;

    /// <summary>
    /// 文字格，寫法見 <see cref="ExcelText.SetText"/>：正式輸出的文字寫進共用字串表。
    /// 超過 Excel 每格上限的文字寫到上限並註明已截斷，記在這張工作表的截斷格數。
    /// </summary>
    public Cell TextCell(uint row, uint column, string? value, uint style = LegacyReportStyles.Body)
    {
        var cell = new Cell { CellReference = Reference(column, row), StyleIndex = _mapStyle(style) };
        if (!string.IsNullOrEmpty(value))
        {
            ExcelText.SetText(cell, value, _part);
        }

        return cell;
    }

    /// <summary>
    /// 給 JET 讀回用的配對資料：照原樣寫出、不截斷，一律寫成 inline string，
    /// 讀回時只要讀這幾格，不必載入整份共用字串表。
    /// </summary>
    public Cell VerbatimTextCell(uint row, uint column, string? value, uint style = LegacyReportStyles.Body)
    {
        var cell = new Cell { CellReference = Reference(column, row), StyleIndex = _mapStyle(style) };
        if (!string.IsNullOrEmpty(value))
        {
            ExcelText.SetVerbatimInlineText(cell, value);
        }

        return cell;
    }

    public Cell NumberCell(uint row, uint column, decimal value, uint style = LegacyReportStyles.Amount) => new()
    {
        CellReference = Reference(column, row),
        StyleIndex = _mapStyle(style),
        DataType = CellValues.Number,
        CellValue = new CellValue(value.ToString(CultureInfo.InvariantCulture))
    };

    public Cell BlankCell(uint row, uint column, uint style = LegacyReportStyles.Body) => new()
    {
        CellReference = Reference(column, row),
        StyleIndex = _mapStyle(style)
    };

    public SheetStat CloseAndSummarize(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stat = new SheetStat(_name, _dataRows);
        Close();
        return stat;
    }

    /// <summary>
    /// 寫完結尾並關閉這張工作表。寫結尾、把緩衝寫出去或關閉壓縮檔項目失敗時往外丟，因為這時失敗代表工作表不完整。
    /// 寫列時丟出例外後 XML 停在半途，再寫結束標記只會丟出新的例外，所以那之後不補結尾。
    /// 寫出的格子比開頁時宣告的範圍少時，dimension 已經寫錯了，不補結尾，丟出程式錯誤。
    /// </summary>
    private void Close()
    {
        try
        {
            if (!_disposed && !_faulted)
            {
                SheetUsedRange.EnsureWrittenAsDeclared(_declaredRange, _writtenRange, _name);
                CloseElements();
                _writer.Dispose();
            }
        }
        finally
        {
            Dispose();
        }
    }

    /// <summary>
    /// 只釋放資源，不會補寫結尾，也不會丟出例外。沒有先關閉就釋放，表示匯出已經失敗或取消，這張工作表的內容用不到了。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ExportResources.ReleaseAll(_writer);
    }

    public static string Reference(uint column, uint row)
    {
        ExcelWorksheetConstraints.EnsureCell(row, column);
        return ColumnLetters(column) + row.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 資料超過範本列數時延伸範本的資料驗證範圍。sqref 以空白分隔多個範圍；先讀出每個範圍的結束列，
    /// 只把結束列等於範本最後一列的範圍延伸到 <paramref name="lastRow"/>，其他範圍照原樣。
    /// </summary>
    public static string ExtendSqref(string sqref, uint templateLastRow, uint lastRow) =>
        string.Join(' ', sqref
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(range =>
            {
                var colon = range.IndexOf(':', StringComparison.Ordinal);
                var end = colon < 0 ? range : range[(colon + 1)..];
                var digits = end.IndexOfAny("0123456789".ToCharArray());
                if (digits <= 0
                    || !uint.TryParse(
                        end[digits..],
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var endRow)
                    || endRow != templateLastRow)
                {
                    return range;
                }
                var extendedEnd = end[..digits] + lastRow.ToString(CultureInfo.InvariantCulture);
                return colon < 0
                    ? range + ":" + extendedEnd
                    : range[..(colon + 1)] + extendedEnd;
            }));

    private void WriteRowCore(uint rowIndex, IReadOnlyList<Cell> cells, double? height)
    {
        ExcelWorksheetConstraints.EnsureCell(rowIndex, 1);
        _writtenRange = _writtenRange.IncludeDeclaredCells(_declaredRange, cells, _name);
        var row = new Row { RowIndex = rowIndex };
        if (height is not null)
        {
            row.Height = height;
            row.CustomHeight = true;
        }

        foreach (var cell in cells)
        {
            row.Append(cell);
        }

        try
        {
            row.WriteTo(_writer);
        }
        catch (Exception error) when (Fault(error, cells))
        {
            throw;
        }
    }

    /// <summary>記下輸出停在半途，之後不再補寫結束標記。取消不算寫入失敗，所以不記下工作表位置。</summary>
    private bool Fault(Exception error, IEnumerable<Cell> cells)
    {
        _faulted = true;
        if (error is not OperationCanceledException)
        {
            ExcelText.MarkWriteFailure(error, _part, cells);
        }

        return false;
    }

    private void CloseElements()
    {
        _writer.WriteEndElement();

        if (_protect)
        {
            new SheetProtection
            {
                Sheet = true,
                Objects = true,
                Scenarios = true,
                SelectLockedCells = false,
                SelectUnlockedCells = false
            }.WriteTo(_writer);
        }

        if (_merges.Count > 0)
        {
            var merges = new MergeCells { Count = (uint)_merges.Count };
            foreach (var range in _merges)
            {
                merges.Append(new MergeCell { Reference = range });
            }

            merges.WriteTo(_writer);
        }

        if (_validations.Count > 0)
        {
            var validations = new DataValidations { Count = (uint)_validations.Count };
            foreach (var (range, formula) in _validations)
            {
                var validation = new DataValidation
                {
                    Type = DataValidationValues.List,
                    AllowBlank = true,
                    ShowErrorMessage = true,
                    SequenceOfReferences = new ListValue<StringValue> { InnerText = range }
                };
                validation.Append(new Formula1(formula));
                validations.Append(validation);
            }

            validations.WriteTo(_writer);
        }

        if (_options?.PageMargins is { } margins)
        {
            new PageMargins
            {
                Left = margins.Left,
                Right = margins.Right,
                Top = margins.Top,
                Bottom = margins.Bottom,
                Header = margins.Header,
                Footer = margins.Footer
            }.WriteTo(_writer);
        }

        if (_options?.PageSetup is { } setup)
        {
            new PageSetup
            {
                Orientation = setup.Orientation,
                PaperSize = setup.PaperSize,
                Scale = setup.Scale,
                FitToWidth = setup.FitToWidth,
                FitToHeight = setup.FitToHeight
            }.WriteTo(_writer);
        }

        _writer.WriteEndElement();
        _writer.WriteEndDocument();
    }

    private void WriteSheetView(ReportSheetOptions? options)
    {
        // Excel 在高 DPI 環境開啟沒有 sheetViews 的新工作表時，可能把列高折半。
        // 所以一定寫出一個指向活頁簿第一個檢視的 sheetView，但沒有指定的顯示設定仍然不寫。
        options ??= new ReportSheetOptions();

        if (options.FreezeRows >= ExcelWorksheetConstraints.MaxRows
            || options.FreezeColumns >= ExcelWorksheetConstraints.MaxColumns)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Freeze pane split exceeds Excel worksheet bounds.");
        }

        var view = new SheetView
        {
            WorkbookViewId = 0U,
            ShowGridLines = options.ShowGridLines,
            ZoomScale = options.ZoomScale,
            ZoomScaleNormal = options.ZoomScaleNormal
        };
        if (options.FreezeRows > 0 || options.FreezeColumns > 0)
        {
            view.Append(new Pane
            {
                HorizontalSplit = options.FreezeColumns > 0 ? options.FreezeColumns : null,
                VerticalSplit = options.FreezeRows > 0 ? options.FreezeRows : null,
                TopLeftCell = Reference(options.FreezeColumns + 1, options.FreezeRows + 1),
                ActivePane = options switch
                {
                    { FreezeRows: > 0, FreezeColumns: > 0 } => PaneValues.BottomRight,
                    { FreezeColumns: > 0 } => PaneValues.TopRight,
                    _ => PaneValues.BottomLeft
                },
                State = PaneStateValues.Frozen
            });
        }

        new SheetViews(view).WriteTo(_writer);
    }

    private static string ColumnLetters(uint column)
    {
        var letters = string.Empty;
        while (column > 0)
        {
            var remainder = (int)((column - 1) % 26);
            letters = (char)('A' + remainder) + letters;
            column = (column - 1) / 26;
        }

        return letters;
    }
}
