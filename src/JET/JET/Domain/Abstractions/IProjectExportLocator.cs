namespace JET.Domain;

/// <summary>
/// 取得案件資料夾位置的介面。正式報告一律由後端的報告 store 寫進目前的案件資料夾，
/// 所以 action payload 不接受實體路徑，wire 也不回傳絕對路徑。
/// 實作是 Infrastructure 的 <c>JetProjectFolder</c>。案件資料夾的路徑只由它決定，它也會檢查 id 是否合法，防止 path traversal。
/// </summary>
public interface IProjectExportLocator
{
    string GetProjectDirectory(string projectId);
}
