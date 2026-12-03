using System.Text.Json;
using JET.AuditCore;
using JET.Domain;

namespace JET.Application;

/// <summary>
/// query.prescreenPage：分頁列出一條逐筆標記的預篩選規則命中的全部分錄。
/// 下一頁從上一頁最後一筆的排序鍵接著讀（keyset 分頁）。
/// 明細是照目前的總帳重新查出來的，所以案件沒有目前的預篩選結果時不列明細，以免列出的分錄和存下的筆數對不上。
/// </summary>
public sealed class QueryPrescreenPageHandler(
    IProjectStore projectStore,
    ProjectSession session) : IApplicationActionHandler
{
    public string Action => "query.prescreenPage";

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = session.RequireActive();
        var ruleKey = PayloadReader.GetRequiredString(payload, "ruleKey");
        if (!PrescreenRuleKeys.FilterableKeys.Contains(ruleKey))
        {
            throw JetPayloadRejection.Create(JetErrorCodes.InvalidPayload, "prescreen_rule_key_invalid");
        }

        var request = PageRequestReader.Read(payload, ResultPageSorting.Prescreen);
        var document = await projectStore.FindAsync(projectId, cancellationToken)
            ?? throw new JetActionException(JetErrorCodes.ProjectNotFound, ProjectFolderMessages.ActiveProjectMissing);

        // 「目前的預篩選結果」和開啟案件時交給畫面的條件相同：讀得到最新一筆、是目前的規則版本，摘要的形狀也正確。
        var latest = await WorkflowResultStateSupport.ReadResultForStateAsync(
            projectId, ResultKind.Prescreen, repositories.Results, static () => { }, cancellationToken);
        if (!WorkflowResultStateSupport.IsUsableResult(latest))
        {
            throw new JetActionException(JetErrorCodes.StaleResult, ResultMessages.PrescreenStale);
        }

        PageResult<PrescreenHitRow> page;
        if (ruleKey == PrescreenRuleKeys.PrepPeriodApproval
            && string.IsNullOrWhiteSpace(document.LastAccountingPeriodDate))
        {
            page = new PageResult<PrescreenHitRow>([], null, request.IncludeTotalCount ? 0 : null);
        }
        else
        {
            // 尾零規則要求幾個 0，和第四步預篩選一樣，由已確認 GL 配對的控制總數算出。
            var glMapping = ruleKey == PrescreenRuleKeys.TrailingZeros
                ? await repositories.MappingStates.FindAsync(projectId, DatasetKind.Gl, cancellationToken)
                : null;
            var context = new FilterConditionContext(
                document.MoneyScale,
                document.LastAccountingPeriodDate,
                document.PeriodStart,
                document.PeriodEnd,
                document.NonWorkingDays)
            {
                ZerosThreshold = TrailingZeroThreshold.FromCommittedGl(glMapping, document.MoneyScale)
            };
            page = await Task.Run(
                () => repositories.PrescreenPages.GetPageAsync(
                    projectId, ruleKey, context, request, cancellationToken),
                cancellationToken);
        }

        var scale = document.MoneyScale;
        return new
        {
            rows = page.Rows.Select(row => (object)new
            {
                entryId = row.EntryId,
                voucherNumber = row.VoucherNumber,
                lineItem = row.LineItem,
                glDate = row.GlDate,
                accountNumber = row.AccountNumber,
                accountName = row.AccountName,
                description = row.Description,
                amount = MoneyScaling.FromScaled(row.AmountScaled, scale),
                drCr = row.DrCr
            }).ToArray(),
            totalCount = page.TotalCount,
            nextCursor = page.NextCursor
        };
    }
}
