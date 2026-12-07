using System.Reflection;
using JET.AuditCore;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 檢查預篩選定位說明的前後端一致性：文字以後端為準，前端存的同一段文字要和後端逐字相同。
/// 畫面上看得到的說明由 AuditCore 的 renderer 產生。有預篩選結果時前端用回應裡的 positioning，
/// 同一份文字的前端鏡像只給還沒有預篩選結果的畫面用（例如流程總覽、第四步卡片與匯出面）。
/// 兩條彙總排在逐筆列出符合條件分錄的規則與可選擇是否產生的預篩選報告之前，這個順序由前端測試核對。
/// </summary>
public sealed class PrescreenPositioningFrontendTests
{
    private static readonly IReadOnlyDictionary<string, string> ExpectedCopy =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AggregateGuidance"] =
                "查看編製人員與較少使用科目的分錄筆數及金額。",
            ["SignalGuidance"] =
                "符合條件的分錄供初步查核",
            ["ReportGuidance"] =
                "可在此產生預篩選報告，或在匯出底稿時一併產生。"
        };

    [Fact]
    public void PositioningCopy_ComesFromAuditCoreAndIsMirroredExactlyByTheFrontend()
    {
        var method = typeof(JetAuditProgram).GetMethod(
            "RenderPrescreenPositioning",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var rendered = method!.Invoke(null, null);
        Assert.NotNull(rendered);

        var frontend = ReadFrontend("js", "ui-core.js")
            + ReadFrontend("js", "steps", "validate-step.js")
            + ReadFrontend("js", "steps", "export-step.js")
            + ReadFrontend("js", "overview-bi.js")
            + ReadFrontend("js", "app.js");
        foreach (var pair in ExpectedCopy)
        {
            var property = rendered!.GetType().GetProperty(pair.Key, BindingFlags.Instance | BindingFlags.Public);
            Assert.NotNull(property);
            Assert.Equal(pair.Value, property!.GetValue(rendered));
            Assert.Contains(pair.Value, frontend, StringComparison.Ordinal);
        }

        Assert.Contains("p.positioning", frontend, StringComparison.Ordinal);
    }

    private static string ReadFrontend(params string[] relativeParts) =>
        File.ReadAllText(Path.Combine(
            new[] { AppContext.BaseDirectory, "wwwroot" }.Concat(relativeParts).ToArray()));
}
