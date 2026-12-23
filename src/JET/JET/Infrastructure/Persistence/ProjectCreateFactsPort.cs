using JET.AuditCore;
using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// 執行 project.create 的實際動作：發布案件資料夾與設定檔、取得案件鎖、建立資料庫，失敗時回復。
/// 案件的設定值都由計畫帶來的 <see cref="ProjectDocument"/> 提供，這裡不決定任何設定值。
/// </summary>
internal sealed class ProjectCreateFactsPort(
    IProjectStore projectStore,
    IProjectCreateBackendPort backendPort,
    ILockService lockService) : IProjectCreateFactsPort
{
    public async Task<ProjectCreateFacts> ExecuteAsync(
        ProjectCreatePlan plan,
        CancellationToken cancellationToken)
    {
        var document = plan.Document;
        IProjectCreateBackendAttempt? backendAttempt = null;
        var lockAcquiredThisCall = false;

        // 案件資料夾要已經存在才能取得案件鎖，所以先發布設定檔。確認案件鎖是這次呼叫新取得的之後，才建立資料庫。
        try
        {
            await projectStore.CreateAsync(document, cancellationToken);
        }
        catch (ProjectStoreCollisionException exception)
        {
            // JsonFileProjectStore 的同名檢查也擋得住兩個建立案件的操作在檢查過後同時發布的情形。
            // 錯誤要標在畫面的哪個欄位由這裡決定：這裡知道名稱是使用者填的還是系統產生的，通用的 project store 不知道。
            throw new JetActionException(
                JetErrorCodes.InvalidPayload,
                plan.HasUserSuppliedProjectName
                    ? $"案件位置已有名為「{exception.ProjectId}」的資料夾，請改用其他案件名稱，或先刪除該資料夾。"
                    : $"系統自動產生的案件名稱「{exception.ProjectId}」已被使用，請重新建立案件。",
                plan.HasUserSuppliedProjectName ? JetErrorFields.ProjectName : null);
        }
        try
        {
            await backendPort.PrepareAsync(document, cancellationToken);

            backendAttempt = await backendPort.BeginAsync(
                document,
                plan.Principal,
                cancellationToken);

            var lockOutcome = await lockService.AcquireAsync(
                document.ProjectId,
                plan.Principal,
                cancellationToken);
            if (lockOutcome is LockOutcome.Held held)
            {
                throw new ProjectCreateLockHeldException(
                    held.LockedBy,
                    held.MachineName,
                    held.LockedUtc);
            }
            if (lockOutcome is not LockOutcome.Acquired { NewlyAcquired: true })
            {
                // 新案件不能沿用同一個帳號已經持有的鎖，一定要是這次新取得的。前一次建立案件釋放鎖失敗時鎖還留著，
                // 這裡直接丟出例外，後一次建立案件才不會拿著那把會隨前一次回復而消失的鎖繼續建立案件。
                throw new ProjectCreateExistingWorkLockException();
            }
            lockAcquiredThisCall = true;

            await backendAttempt.PrepareAsync(cancellationToken);

            return new ProjectCreateFacts(
                document,
                plan.Principal,
                lockAcquiredThisCall,
                backendAttempt);
        }
        catch
        {
            await RollbackCoreAsync(
                document,
                backendAttempt,
                lockAcquiredThisCall,
                plan.Principal,
                CancellationToken.None);

            throw;
        }
    }

    public async Task CompleteAsync(
        ProjectCreateFacts facts,
        CancellationToken cancellationToken)
    {
        await facts.BackendAttempt.CommitAsync(cancellationToken);
        try
        {
            // 資料庫建好、確定案件建立成功之後才刪「建立中」標記。
            await projectStore.CompleteCreateAsync(facts.Document.ProjectId, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 案件已經建立完成，標記刪不掉不影響結果。下次開啟案件確認資料庫已經建好後會再刪一次。
        }
    }

    public Task RollbackAsync(
        ProjectCreateFacts facts,
        CancellationToken cancellationToken) =>
        RollbackCoreAsync(
            facts.Document,
            facts.BackendAttempt,
            facts.LockAcquiredThisCall,
            facts.Principal,
            cancellationToken);

    private async Task RollbackCoreAsync(
        ProjectDocument document,
        IProjectCreateBackendAttempt? backendAttempt,
        bool lockAcquiredThisCall,
        string principal,
        CancellationToken cancellationToken)
    {
        var cleanupFailed = false;

        // 案件鎖必須先釋放，再回復資料庫。順序反過來的話，同一個帳號等待中的建立案件操作可能先繼承舊鎖，隨後又被這次的釋放刪掉。
        if (lockAcquiredThisCall)
        {
            try
            {
                await lockService.ReleaseAsync(
                    document.ProjectId,
                    principal,
                    cancellationToken);
            }
            catch (Exception)
            {
                cleanupFailed = true;
            }
        }

        if (backendAttempt is not null)
        {
            try
            {
                await backendAttempt.RollbackAsync(cancellationToken);
            }
            catch (Exception)
            {
                cleanupFailed = true;
            }
        }

        if (cleanupFailed)
        {
            // 回復資料庫或釋放案件鎖失敗時保留資料夾，留下判斷殘留狀態需要的依據。
            return;
        }

        try
        {
            await projectStore.DeleteAsync(document.ProjectId, cancellationToken);
        }
        catch (Exception)
        {
            // 案件資料夾刪不掉時不往外丟，免得蓋掉原本建立案件失敗的例外。
        }
    }
}
