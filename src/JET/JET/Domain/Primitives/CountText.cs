using System.Globalization;

namespace JET.Domain;

/// <summary>
/// 後端訊息裡的數量一律用這裡的寫法，畫面上的筆數、列數這類數量會加上千分位。
/// Excel 列號、第幾組第幾條、頁碼這類位置，以及年份、日期、傳票號碼、科目代號這類代碼都不是數量，不要用這裡格式化。
/// 前端的對應是 ui-core.js 的 <c>countText</c>。
/// </summary>
public static class CountText
{
    public static string Format(long value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
