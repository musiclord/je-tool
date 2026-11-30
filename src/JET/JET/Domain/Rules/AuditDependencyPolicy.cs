namespace JET.Domain;

/// <summary>
/// 會讓既有審計結果失效的上游 mutation。這些名稱描述的是資料修改事件，和
/// repository 或 provider 的實作無關。
/// </summary>
internal enum AuditMutation
{
    GlImport,
    GlProjection,
    TbImport,
    TbProjection,
    Calendar,
    AccountMapping,
    AuthorizedPreparer,
    PreparationDate,
    AccountCategory
}

/// <summary>
/// 上游 mutation 對衍生審計資料的確切影響。上游修改時會清除下游的結果。
/// 凡是會讓篩選命中過期的修改，也會一併清掉所有已存的篩選情境定義，不留下需要逐一修正的舊情境。
/// GL control total 是明列出來的保留例外，避免呼叫端圖方便擴大清除範圍。
/// </summary>
internal sealed record AuditDependencyImpact(
    bool InvalidateValidation,
    bool InvalidatePrescreen,
    bool InvalidateFilterHits,
    bool InvalidateFilterScenarioDefinitions,
    bool ClearGlControlTotal,
    bool ClearAccountMapping);

/// <summary>
/// 資料驗證、預篩選與篩選結果的失效矩陣只在 Domain 的這個類別定義。
/// Infrastructure 只能使用這裡算出的結果，不能自己另寫一份 scope switch。
/// </summary>
internal static class AuditDependencyPolicy
{
    internal static AuditDependencyImpact For(AuditMutation mutation) => mutation switch
    {
        AuditMutation.GlImport or AuditMutation.GlProjection or AuditMutation.TbImport or AuditMutation.TbProjection =>
            Impact(validation: true, prescreen: true, filterHits: true, clearAccountMapping: true),
        AuditMutation.Calendar or AuditMutation.AccountMapping or AuditMutation.AuthorizedPreparer or AuditMutation.PreparationDate =>
            Impact(validation: false, prescreen: true, filterHits: true),
        AuditMutation.AccountCategory =>
            Impact(validation: false, prescreen: true, filterHits: true),
        _ => throw new ArgumentOutOfRangeException(nameof(mutation), mutation, null)
    };

    private static AuditDependencyImpact Impact(
        bool validation,
        bool prescreen,
        bool filterHits,
        bool clearAccountMapping = false) =>
        new(
            validation,
            prescreen,
            filterHits,
            // 情境定義和命中一起失效或一起保留。總帳與試算表的資料修改也用同一條規則。
            InvalidateFilterScenarioDefinitions: filterHits,
            ClearGlControlTotal: false,
            ClearAccountMapping: clearAccountMapping);
}
