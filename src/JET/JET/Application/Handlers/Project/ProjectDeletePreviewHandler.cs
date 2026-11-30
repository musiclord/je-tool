using System.Text.Json;
using JET.Domain;

namespace JET.Application;

/// <summary>算出刪除案件前確認畫面要顯示的報告數量。這裡只讀指定案件的報告索引，不會載入案件，也不會切換目前的 session。</summary>
public sealed class ProjectDeletePreviewHandler : IApplicationActionHandler
{
    private readonly IProjectStore _projectStore;
    private readonly ProjectRepositoryCatalog _repositoryCatalog;

    internal ProjectDeletePreviewHandler(IProjectStore projectStore, ProjectRepositoryCatalog repositoryCatalog)
    {
        this._projectStore = projectStore;
        this._repositoryCatalog = repositoryCatalog;
    }

    public string Action => "project.deletePreview";

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var requestedId = PayloadReader.GetRequiredString(payload, "projectId");
        var document = await _projectStore.FindAsync(requestedId, cancellationToken)
            ?? throw new JetActionException(JetErrorCodes.ProjectNotFound,
                "找不到案件。請重新整理案件清單，並確認案件資料夾仍在原來的位置。");
        var projectId = document.ProjectId;
        var reports = await _repositoryCatalog.For(document.DatabaseProvider).ReportStore
            .ListAsync(projectId, cancellationToken);
        // 索引裡可能有同名的歷史項目，所以只計仍確認存在的實際檔案，同名的只算一次。索引沒有列出的其他檔案，由畫面另外寫明會一併刪除。
        var existing = reports.Where(item => item.FileState != ReportFileState.Missing
                && item.Kind != ReportKind.AccountMapping)
            .DistinctBy(item => item.RelativeFileName,
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        return new
        {
            projectId,
            databaseProvider = document.DatabaseProvider,
            reportCount = existing.Count(item => item.Kind != ReportKind.WorkingPaper),
            workingPaperCount = existing.Count(item => item.Kind == ReportKind.WorkingPaper)
        };
    }
}
