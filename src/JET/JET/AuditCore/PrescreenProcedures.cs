using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 預篩選各規則缺少案件資料時的處理：缺資料的規則判為 N/A 並寫出原因，其他規則照常執行。
/// 這個類別只給 <see cref="JetAuditProgram"/> 使用，組出 action 回應仍由 Application 負責。
/// </summary>
internal static class PrescreenProcedures
{
    /// <summary>週末與假日卡只檢查了總帳日期時，放在核准側原因前面的一句。</summary>
    internal const string OnlyGlDateChecked = "只檢查了總帳日期。";

    /// <summary>
    /// 規則需要哪些案件資料只看規則需求表，第五步與前端的停用說明也用同一張表。不能執行時每個原因寫一句，說明缺什麼、要到哪裡補。
    /// </summary>
    public static ProcedureVerdict Evaluate(
        ProcedureDefinition definition,
        AuditProjectSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(snapshot);

        var facts = snapshot.RuleFacts();
        var unmet = JetRuleRequirements.Unmet(JetRuleRequirements.PrescreenRules[WireKey(definition.Slug)], facts);
        var reason = unmet.Count == 0 ? null : JetRuleRequirements.PrescreenSentences(unmet, facts.CategoryLabels);

        return new ProcedureVerdict(
            definition,
            IsApplicable: reason is null,
            NaReason: reason);
    }

    /// <summary>
    /// 合併週末卡或假日卡過帳側與核准側的原因，兩張卡共用這個方法。過帳側不能執行時整張卡無法執行，兩側缺的東西各寫一句，重複的只寫一次。
    /// 只有核准側不能執行時，畫面照常顯示過帳側的筆數與明細，另外說明只檢查了總帳日期。
    /// </summary>
    internal static PrescreenActivityReasons ActivityReasons(
        AuditProjectSnapshot snapshot,
        string postingSlug,
        string approvalSlug)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var facts = snapshot.RuleFacts();
        var posting = JetRuleRequirements.Unmet(JetRuleRequirements.PrescreenRules[WireKey(postingSlug)], facts);
        var approval = JetRuleRequirements.Unmet(JetRuleRequirements.PrescreenRules[WireKey(approvalSlug)], facts);
        if (posting.Count > 0)
        {
            return new PrescreenActivityReasons(
                JetRuleRequirements.PrescreenSentences(posting.Concat(approval).Distinct().ToArray(), facts.CategoryLabels),
                null);
        }

        return new PrescreenActivityReasons(
            null,
            approval.Count == 0 ? null : OnlyGlDateChecked + JetRuleRequirements.PrescreenSentences(approval, facts.CategoryLabels));
    }

    private static string WireKey(string slug) =>
        RuleCatalog.All.Single(rule => string.Equals(rule.Slug, slug, StringComparison.Ordinal)).WireKey;

    /// <summary>
    /// 讀取既有的預篩選摘要時補上目前的定位說明，不會重新計算 status、count 或任何審計結果，也不會回寫原本的紀錄。
    /// </summary>
    internal static JsonElement RenderSummary(string summaryJson)
    {
        var root = JsonNode.Parse(summaryJson)
            ?? throw new InvalidOperationException("prescreen summary 不能是 JSON null。");
        if (root is JsonObject summary)
        {
            summary["positioning"] = JsonSerializer.SerializeToNode(
                PrescreenPositioningRenderer.Render(), JetJsonStorage.Options);
        }
        return JsonSerializer.SerializeToElement(root, JetJsonStorage.Options);
    }
}

/// <summary>
/// 週末或假日卡的原因。<see cref="NaReason"/> 只在整張卡無法執行時有值。<see cref="ApprovalNaReason"/> 只在
/// 過帳側照常執行、核准側不能執行時有值，內容會說明只檢查了總帳日期。
/// </summary>
internal sealed record PrescreenActivityReasons(string? NaReason, string? ApprovalNaReason);
