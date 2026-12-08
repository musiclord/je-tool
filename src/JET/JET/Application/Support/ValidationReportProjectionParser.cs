using System.Text.Json;
using JET.Domain;

namespace JET.Application;

/// <summary>
/// 把 validation_result 裡儲存的驗證結果摘要 JSON，轉成寫報告的程式要用的 <see cref="ValidationReportProjection"/>。
/// JSON 欄位名稱只在 Application 解讀。轉出來的物件只有摘要內容，不帶整份 GL 與 TB 資料列。
/// </summary>
internal static class ValidationReportProjectionParser
{
    internal static ValidationReportProjection Parse(string summaryJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(summaryJson);

        try
        {
            using var document = JetJsonStorage.Parse(summaryJson);
            var root = document.RootElement;
            ValidationSummaryShapeValidator.Require(root);
            var stats = root.GetProperty("stats");
            var blankRecords = root.GetProperty("blankRecordsTest");
            var voucherBalance = root.GetProperty("voucherBalanceTest");
            var sourceQuality = root.GetProperty("sourceQuality");

            return new ValidationReportProjection(
                Net: GetDecimal(stats, "net"),
                TotalDebit: GetDecimal(stats, "totalDebit"),
                TotalCredit: GetDecimal(stats, "totalCredit"),
                GlRowCount: GetLong(stats, "glRowCount"),
                CompletenessDiffAccountCount: RuleCount(
                    root,
                    "completenessTest",
                    "diffAccountCount"),
                UnbalancedVoucherCount: GetLong(
                    voucherBalance,
                    "unbalancedVoucherCount"),
                BlankAccountNumberCount: GetLong(blankRecords, "blankAccountNumberCount"),
                BlankVoucherNumberCount: GetLong(blankRecords, "blankVoucherNumberCount"),
                BlankDescriptionCount: GetLong(blankRecords, "blankDescriptionCount"),
                // 形狀檢查已確認筆數與原因恰好一個有值。筆數是 null 就是傳票核准日不可用。
                ApprovalDateNotInPeriodCount: blankRecords.GetProperty("approvalDateNotInPeriodCount").ValueKind == JsonValueKind.Null
                    ? null
                    : GetLong(blankRecords, "approvalDateNotInPeriodCount"),
                SourceQualityFindingCount: GetLong(sourceQuality, "findingCount"),
                CompletenessNaNote: JET.AuditCore.AccountComparisonProcedure.ReportNote(CompletenessNaReason(root)));
        }
        catch (Exception exception) when (exception is JsonException or FormatException or OverflowException)
        {
            throw new JetActionException(
                JetErrorCodes.StaleResult,
                JET.AuditCore.CompletenessEligibility.IncompleteValidationReason,
                innerException: exception);
        }
    }

    /// <summary>
    /// 讀出這次驗證抽樣實際使用的隨機種子，資料可靠性抽樣清單與底稿 Step 2 寫出這個值。
    /// 這裡不讀案件設定檔，因為設定檔可能在抽樣之後被改過。只要沒有重新執行資料驗證，樣本就仍是這個種子抽出來的。
    /// </summary>
    internal static long ParseSampleSeed(string summaryJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(summaryJson);

        try
        {
            using var document = JetJsonStorage.Parse(summaryJson);
            var root = document.RootElement;
            ValidationSummaryShapeValidator.Require(root);
            return root.GetProperty("infSamplingTest").GetProperty("seed").GetInt64();
        }
        catch (Exception exception) when (exception is JsonException or FormatException or OverflowException)
        {
            throw new JetActionException(
                JetErrorCodes.StaleResult,
                JET.AuditCore.CompletenessEligibility.IncompleteValidationReason,
                innerException: exception);
        }
    }

    private static string? CompletenessNaReason(JsonElement root) =>
        root.TryGetProperty("completenessTest", out var completeness)
        && completeness.TryGetProperty("naReason", out var reason)
        && reason.ValueKind == JsonValueKind.String
            ? reason.GetString()
            : null;

    private static long RuleCount(
        JsonElement root,
        string section,
        string property) =>
        root.TryGetProperty(section, out var value)
            ? GetLong(value, property)
            : 0;

    private static long GetLong(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
        {
            return 0;
        }

        return value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var number)
            ? number
            : 0;
    }

    private static decimal GetDecimal(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetDecimal(out var number))
        {
            return 0;
        }

        return number;
    }
}
