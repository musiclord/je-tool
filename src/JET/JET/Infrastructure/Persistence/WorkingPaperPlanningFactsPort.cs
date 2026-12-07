using JET.AuditCore;
using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// 匯出工作底稿前，替 AuditCore 的 <see cref="WorkingPaperPlan"/> 查幾件事：完整性有沒有差異科目、
/// 有沒有借貸不平的傳票（兩者都只讀第一筆，看有沒有）、每個已儲存情境的命中數（情境最多十個），以及 GL 與 TB 的欄位定義。
/// 底稿各工作表的資料列不在這裡讀，由寫底稿的程式另外分頁讀取。
/// </summary>
internal sealed class WorkingPaperPlanningFactsPort(
    ICompletenessDiffPageRepository completenessDiffs,
    IVoucherBalancePageRepository voucherBalances,
    IHighRiskSummaryScenariosRepository scenarioCounts,
    IFieldInfoFactsPort fieldInfos) : IWorkingPaperPlanningFactsPort
{
    public async Task<WorkingPaperPlanningFacts> ExecuteAsync(
        WorkingPaperPlan plan,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var request = plan.Request;
        var firstRow = new PageRequest(null, 1);
        // 逐科目比對無法執行時不讀差異科目，因為這時只出現在 GL 的科目都會被當成差異，不能拿來決定 Step1-3。
        var accountComparisonApplicable = AccountComparisonProcedure.IsApplicable(request.CompletenessNaReason);
        var hasCompletenessDifferences = accountComparisonApplicable
            && (await completenessDiffs.GetPageAsync(
                request.ProjectId,
                request.MoneyScale,
                request.PeriodStart,
                request.PeriodEnd,
                firstRow,
                cancellationToken)).Rows.Count > 0;
        var unbalanced = await voucherBalances.GetPageAsync(
            request.ProjectId,
            request.MoneyScale,
            request.PeriodStart,
            request.PeriodEnd,
            firstRow,
            cancellationToken);
        var counts = await scenarioCounts.GetCountsAsync(
            request.ProjectId,
            cancellationToken);
        var targetTbDefinitions = await fieldInfos.ReadAsync(
            request.ProjectId,
            DatasetKind.Tb,
            FieldInfoScope.Target,
            cancellationToken);
        var targetGlDefinitions = await fieldInfos.ReadAsync(
            request.ProjectId,
            DatasetKind.Gl,
            FieldInfoScope.Target,
            cancellationToken);
        RequireTargetDefinitions(targetGlDefinitions, JetErrorCodes.GlMappingNotConfirmed, MappingMessages.GlNotConfirmed);
        // 沒有 TB 也能匯出底稿，只有逐科目比對能執行時才要求 TB 的欄位定義。
        // TB 的配對還沒確認時沒有專用的錯誤碼，所以回 invalid_project_schema。
        if (accountComparisonApplicable)
        {
            RequireTargetDefinitions(targetTbDefinitions, JetErrorCodes.InvalidProjectSchema, MappingMessages.TbNotConfirmed);
        }

        return new WorkingPaperPlanningFacts(
            hasCompletenessDifferences,
            unbalanced.Rows.Count > 0,
            counts,
            targetTbDefinitions,
            targetGlDefinitions);
    }

    private static void RequireTargetDefinitions(
        IReadOnlyList<FieldInfo> definitions,
        string errorCode,
        string message)
    {
        // 底稿欄位定義在提交欄位配對時寫入，每次匯入都會清掉。缺少代表這一側尚未匯入，
        // 或最近一次匯入後還沒有重新確認欄位配對，所以訊息和其他未確認配對的情況相同。
        if (definitions.Count == 0)
        {
            throw new JetActionException(errorCode, message);
        }
    }
}
