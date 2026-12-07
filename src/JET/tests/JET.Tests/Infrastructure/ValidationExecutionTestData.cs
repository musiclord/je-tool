using JET.AuditCore;
using JET.Domain;

namespace JET.Tests.Infrastructure;

// 正式 port 必須在同一個交易裡儲存 summary。測試取得 facts 也經過正式 port，不另開一個提交樣本的入口。
internal static class ValidationExecutionTestData
{
    internal static async Task<ValidationFacts> ExecuteForFactsAsync(
        IValidationFactsPort port, ValidationPlan plan, CancellationToken cancellationToken)
    {
        ValidationFacts? captured = null;
        await port.ExecuteAsync(plan, facts =>
        {
            captured = facts;
            // 這些測試只看資料庫裡的 facts，所以用一份標明測試用途、內容不解讀的摘要走完同一套寫入流程，不假造現行格式的驗證摘要。
            return new ResultRecord(plan.Request.ResultId, ResultKind.Validation, plan.Request.GeneratedUtc,
                "{\"testPurpose\":\"validation-facts-oracle\"}");
        }, cancellationToken);
        return captured ?? throw new InvalidOperationException("Validation did not invoke its finalizer.");
    }
}
