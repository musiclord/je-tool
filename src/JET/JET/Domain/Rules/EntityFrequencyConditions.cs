namespace JET.Domain;

/// <summary>第五步「科目與人員統計」條件看科目或人員在所選篩選範圍內出現幾次，和預篩選固定的較少使用規則分開。</summary>
public static class EntityFrequencyConditions
{
    public static readonly IReadOnlyList<string> Fields = ["accountNumber", "createdBy", "approvedBy"];
    public static readonly IReadOnlyDictionary<string, string> Operators = new Dictionary<string, string>
    {
        ["equals"] = "等於", ["lessThan"] = "小於", ["greaterThan"] = "大於", ["between"] = "介於",
        ["lessThanOrEqual"] = "小於或等於", ["greaterThanOrEqual"] = "大於或等於"
    };

    /// <summary>欄位有沒有配對到來源欄由規則需求表檢查，這裡只檢查統計的欄位、單位、比較方式與次數。</summary>
    internal static void Validate(FilterConditionSpec rule, string label, List<string> errors)
    {
        if (rule.Field is null || !Fields.Contains(rule.Field))
            FilterScenarioCorruption.Add(errors, label, "entity_frequency_field_invalid");
        if (rule.CountUnit is not ("entries" or "vouchers")) FilterScenarioCorruption.Add(errors, label, "entity_frequency_unit_invalid");
        if (rule.CountOperator is null || !Operators.ContainsKey(rule.CountOperator)) FilterScenarioCorruption.Add(errors, label, "entity_frequency_operator_invalid");
        if (rule.CountFrom is not (>= 0)) errors.Add($"{label}：次數須為 0 以上的整數");
        if (rule.CountOperator == "between")
        {
            if (rule.CountTo is not (>= 0))
                errors.Add($"{label}：上限須為 0 以上的整數");
            else if (rule.CountFrom is >= 0 && rule.CountTo < rule.CountFrom)
                errors.Add($"{label}：上限小於下限");
        }
    }
}
