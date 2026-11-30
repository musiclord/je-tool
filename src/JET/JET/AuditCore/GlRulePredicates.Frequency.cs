using JET.Domain;

namespace JET.AuditCore;

internal sealed partial class GlRulePredicates
{
    /// <summary>第五步「科目與人員統計」條件：欄位、計算單位、比較方式與次數都來自條件本身。</summary>
    public string EntityFrequency(FilterSqlParameterPlanBuilder parameters, FilterConditionSpec rule,
        FilterConditionContext context, string schemaPrefix) =>
        EntityFrequency(parameters, rule.Field ?? string.Empty, rule.CountUnit ?? string.Empty, rule.CountOperator ?? string.Empty,
            rule.CountFrom!.Value, rule.CountTo, context, schemaPrefix);

    /// <summary>
    /// 判斷科目或人員在所選篩選範圍內的分錄筆數或傳票張數是否符合比較條件。
    /// 第四步照舊版沒有「編製分錄較少的人員」與「使用較少的科目」這兩條規則，
    /// 第五步欄位條件裡的同名常用查法會呼叫這個方法，預設 11 筆以下只是畫面帶入的參數。
    /// 人員（建立人員、核准人員）依去掉頭尾空白後不分大小寫的識別值分組，和人員清單、編製等於核准用同一套規則。
    /// 科目編號只去掉頭尾空白，不轉換大小寫。空白的科目或人員不列入統計。門檻值用參數綁定，子查詢與外層查詢共用同一個篩選範圍。
    /// </summary>
    public string EntityFrequency(FilterSqlParameterPlanBuilder parameters, string field, string countUnit, string countOperator,
        int countFrom, int? countTo, FilterConditionContext context, string schemaPrefix)
    {
        var column = field switch
        {
            JetFieldCatalog.GlAccountNumber => "account_number",
            JetFieldCatalog.GlCreatedBy => "created_by",
            JetFieldCatalog.GlApprovedBy => "approved_by",
            _ => throw new InvalidOperationException("Unknown frequency field.")
        };
        var count = countUnit switch
        {
            "entries" => "COUNT(*)",
            // 和傳票清單的算法一致：同一個案件裡同一個號碼算一張，NULL 號碼不計入張數。
            "vouchers" => "COUNT(DISTINCT f.voucher_number)",
            _ => throw new InvalidOperationException("Unknown frequency unit.")
        };
        var from = NextParam(parameters, countFrom);
        var comparison = countOperator switch
        {
            "equals" => $"{count} = {from}", "lessThan" => $"{count} < {from}",
            "greaterThan" => $"{count} > {from}", "lessThanOrEqual" => $"{count} <= {from}",
            "greaterThanOrEqual" => $"{count} >= {from}",
            "between" => $"{count} BETWEEN {from} AND {NextParam(parameters, countTo!.Value)}",
            _ => throw new InvalidOperationException("Unknown frequency comparison.")
        };
        var isPerson = field is JetFieldCatalog.GlCreatedBy or JetFieldCatalog.GlApprovedBy;
        string Key(string alias) => isPerson ? PersonIdentity.Key(dialect, $"{alias}.{column}") : dialect.Trim($"{alias}.{column}");
        return $"{Key("g")} IN (SELECT {Key("f")} FROM {schemaPrefix}gl f " +
            $"WHERE {populationScopePredicate(context, "f")} AND {SqlBlankText.IsNotBlank(dialect, $"f.{column}")} " +
            $"GROUP BY {Key("f")} HAVING {comparison})";
    }
}
