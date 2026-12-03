namespace JET.AuditCore;

/// <summary>
/// 預篩選在畫面上的定位說明。這些句子會影響使用者怎麼解讀結果，所以只由 AuditCore 產生。
/// Application 只把它轉成 action 回應的格式，前端照著顯示並負責版面。
/// </summary>
internal sealed record PrescreenPositioning(
    string AggregateGuidance,
    string SignalGuidance,
    string ReportGuidance);

internal static class PrescreenPositioningRenderer
{
    internal static PrescreenPositioning Render() => new(
        AggregateGuidance:
            "查看編製人員與較少使用科目的分錄筆數及金額。",
        SignalGuidance:
            "符合條件的分錄供初步查核",
        ReportGuidance:
            "可在此產生預篩選報告，或在匯出底稿時一併產生。");
}
