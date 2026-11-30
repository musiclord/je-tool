using System.Text.Json;
using JET.Domain;

namespace JET.Application;

/// <summary>
/// import.previewFile：匯入前預覽一個來源的前幾列。
/// 不需要先開啟案件，只會讀取檔案，不會留下任何變更。回傳正規化後的標頭，以及最多 limit 列的原始內容，
/// 讓匯入精靈判斷這份檔案有沒有標頭列。讀檔與正規化的做法和 import.inspectFile、正式匯入相同。
/// 文字檔可以帶 encoding 與 delimiter，所以檢視失敗後改選編碼重試也走這個 action；只讀到一欄時回 notices。
/// 讀到的列裡有公式、卻沒有存計算結果的儲存格時，notices 也多一則提醒。
/// 失敗時附上匯入診斷：階段、格式、編碼、分隔符。
/// </summary>
public sealed class ImportPreviewFileHandler(ITabularFileReader reader) : IApplicationActionHandler
{
    public string Action => "import.previewFile";

    // 預設和上限都是 10，兩者刻意設成相同，要改時兩個一起改。
    internal const int DefaultLimit = 10;
    internal const int MaxLimit = 10;

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var filePath = PayloadReader.GetRequiredString(payload, "filePath");

        if (!File.Exists(filePath))
        {
            throw new JetActionException(JetErrorCodes.FileNotFound, $"找不到檔案「{Path.GetFileName(filePath)}」，請確認檔案還在原位置後重新選檔。");
        }

        if (!reader.Supports(filePath))
        {
            throw new JetActionException(
                JetErrorCodes.UnsupportedFileType,
                $"不支援的檔案類型「{Path.GetExtension(filePath)}」，支援 .xlsx、.xlsm、.xls、.csv、.txt，以及 Access .mdb、.accdb。");
        }

        // 預覽讀到的列裡有公式、卻沒有存計算結果的格數，放進 notices。
        var formulas = new FormulaWithoutResultTally();
        var request = TabularSourcePayload.Parse(payload, filePath) with { FormulasWithoutResult = formulas };
        var format = Path.GetExtension(filePath).ToLowerInvariant();

        var limit = Math.Clamp(
            PayloadReader.GetOptionalInt(payload, "limit") ?? DefaultLimit, 1, MaxLimit);

        // 讀檔移到 UI thread 以外執行，和 import.inspectFile、正式匯入的做法相同。
        var (columns, sampleRows) = await Task.Run(
            async () =>
            {
                IReadOnlyList<string> cols;
                try
                {
                    cols = await reader.ReadColumnsAsync(request, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error)
                {
                    ImportFailureDiagnostics.Attach(error, ImportSourceDiagnostics.Context(ImportFailureStage.Header, format, request));
                    throw ImportSourceDiagnostics.AsActionError(error, filePath);
                }

                var rows = new List<string?[]>();
                try
                {
                    await foreach (var row in reader.ReadRowsAsync(request, cancellationToken))
                    {
                        rows.Add(ProjectRow(row, cols));
                        if (rows.Count >= limit)
                        {
                            break; // 讀滿 limit 列就停；迭代器釋放後，reader 不再往下讀檔。
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error)
                {
                    ImportFailureDiagnostics.Attach(error, ImportSourceDiagnostics.Context(ImportFailureStage.Rows, format, request)
                        with { LastCompletedRow = rows.Count });
                    throw ImportSourceDiagnostics.AsActionError(error, filePath);
                }

                return (cols, rows);
            },
            cancellationToken);

        var isTextFile = format is ".csv" or ".txt";
        var notices = new List<string>();
        if (isTextFile && columns.Count == 1)
        {
            notices.Add(TabularSourceNotices.SingleColumn);
        }

        if (TabularSourceNotices.FormulaWithoutResult(formulas) is { } formulaNotice)
        {
            notices.Add(formulaNotice);
        }

        return new
        {
            columns,
            sampleRows,
            notices = notices.Count > 0 ? notices : null
        };
    }

    /// <summary>StagingRow.Values 只存有內容的儲存格。這裡照 columns 的順序排成陣列，沒有值的位置放 null。</summary>
    private static string?[] ProjectRow(StagingRow row, IReadOnlyList<string> columns)
    {
        var cells = new string?[columns.Count];
        for (var i = 0; i < columns.Count; i++)
        {
            cells[i] = row.Values.TryGetValue(columns[i], out var value) ? value : null;
        }

        return cells;
    }
}
