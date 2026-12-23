using JET.Domain;

namespace JET.Application;

internal interface IProjectSessionPublisher
{
    void Enter(string projectId, ProjectRepositories repositories);

    bool Leave(string expectedProjectId);
}

/// <summary>作用中案件的快照：案件編號連同建立案件或載入時選定的那一組資料存取物件。</summary>
internal sealed record ActiveProject(string ProjectId, ProjectRepositories Repositories);

/// <summary>
/// 執行期 session：記住目前載入的 projectId，以及建立案件或載入時依資料庫種類選定的那一組 repository，
/// 不保存資料內容。Infrastructure 不讀這份狀態，由 handler 取得後以參數傳給 repository。
/// </summary>
public sealed class ProjectSession : IProjectSessionPublisher
{
    private readonly Lock _gate = new();
    private ActiveProject? _current;

    public string? CurrentProjectId
    {
        get
        {
            lock (_gate)
            {
                return _current?.ProjectId;
            }
        }
    }

    /// <summary>目前案件的快照。沒有作用中案件時為 null。只由 <see cref="Enter(string, ProjectRepositories)"/> 發布。</summary>
    internal ActiveProject? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>在同一個鎖裡一起換上目前案件與它的資料庫組，建立案件與載入成功時使用。</summary>
    internal void Enter(string projectId, ProjectRepositories repositories)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(repositories);
        var active = new ActiveProject(projectId, repositories);
        lock (_gate)
        {
            _current = active;
        }
    }

    void IProjectSessionPublisher.Enter(string projectId, ProjectRepositories repositories) =>
        Enter(projectId, repositories);

    /// <summary>
    /// 只有目前案件仍是 <paramref name="expectedProjectId"/> 時才清除並回傳 true。已經換成別的案件時不動，回傳 false。
    /// 這樣比較晚才執行的放鎖或刪除，不會把這段期間已經切換過去的新案件清掉。
    /// </summary>
    public bool Leave(string expectedProjectId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedProjectId);
        lock (_gate)
        {
            if (!string.Equals(_current?.ProjectId, expectedProjectId, StringComparison.Ordinal))
            {
                return false;
            }

            _current = null;
            return true;
        }
    }

    public string RequireProjectId()
    {
        return CurrentProjectId ?? throw NoActiveProject();
    }

    /// <summary>
    /// 取得作用中案件的快照。handler 在一開始取一次，之後只用這份快照裡的 repository，
    /// 即使其間另一個請求切換了案件也不會混用資料庫。
    /// </summary>
    internal ActiveProject RequireActive()
    {
        return Current ?? throw NoActiveProject();
    }

    private static JetActionException NoActiveProject() =>
        new(
            JetErrorCodes.NoActiveProject,
            "尚未開啟案件。");
}
