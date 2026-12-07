using System.Data.Common;
using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// 高風險條件彙總的可選情境範圍。null 代表 UI 所需的全情境查詢。非 null 時只允許
/// 已儲存情境上限以內的位置。SQL 只串接由索引產生的參數名，位置值一律綁定。
/// </summary>
internal sealed class HighRiskSummaryScenarioSqlScope
{
    private readonly int[] _positions;
    private readonly string _parameterNamePrefix;

    private HighRiskSummaryScenarioSqlScope(
        bool isRestricted,
        int[] positions,
        string parameterNamePrefix)
    {
        IsRestricted = isRestricted;
        this._positions = positions;
        this._parameterNamePrefix = parameterNamePrefix;
    }

    public bool IsRestricted { get; }

    public bool IsEmpty => IsRestricted && _positions.Length == 0;

    public string Predicate(string columnExpression = "fs.position") => !IsRestricted
        ? string.Empty
        : $"AND {columnExpression} IN (" +
          string.Join(", ", Enumerable.Range(0, _positions.Length).Select(index => $"@{_parameterNamePrefix}{index}")) +
          ") ";

    public static HighRiskSummaryScenarioSqlScope Create(
        IReadOnlyList<int>? scenarioPositions) =>
        Create(scenarioPositions, "scenarioPosition");

    public static HighRiskSummaryScenarioSqlScope CreateHitVoucher(
        IReadOnlyList<int> scenarioPositions) =>
        Create(scenarioPositions, "hitVoucherScenarioPosition");

    private static HighRiskSummaryScenarioSqlScope Create(
        IReadOnlyList<int>? scenarioPositions,
        string parameterNamePrefix)
    {
        if (scenarioPositions is null)
        {
            return new HighRiskSummaryScenarioSqlScope(false, [], parameterNamePrefix);
        }

        var normalized = scenarioPositions.Distinct().Order().ToArray();
        if (normalized.Length > FilterScenarioLimits.MaxSavedScenarios
            || normalized.Any(position => position < 1 || position > FilterScenarioLimits.MaxSavedScenarios))
        {
            throw new ArgumentOutOfRangeException(
                nameof(scenarioPositions),
                $"High-risk summary scenario positions must contain at most {FilterScenarioLimits.MaxSavedScenarios} values "
                + $"in the range 1..{FilterScenarioLimits.MaxSavedScenarios}.");
        }

        return new HighRiskSummaryScenarioSqlScope(true, normalized, parameterNamePrefix);
    }

    public void AddParameters(DbCommand command)
    {
        for (var index = 0; index < _positions.Length; index++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = $"@{_parameterNamePrefix}{index}";
            parameter.Value = _positions[index];
            command.Parameters.Add(parameter);
        }
    }
}
