using JET.Domain;

namespace JET.Tests.Application;

// 匯出必須讀完整的目前來源，所以這兩個替身只給明確表示沒有篩選情境的 seam fixture 使用，
// 不加進 Unconfigured 的預設值。其他沒有宣告的依賴仍維持 null，用到時會立即失敗。
internal static class EmptyReportStateTestData
{
    internal static IResultStaleStateStore StaleStates { get; } = new EmptyStaleStates();
    internal static IFilterScenarioStore Scenarios { get; } = new EmptyScenarios();

    private sealed class EmptyStaleStates : IResultStaleStateStore
    {
        public Task InvalidateForPreparationDateChangeAsync(string projectId, string? preparationDate, Func<CancellationToken, Task> saveSettings, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AuditResultStaleState> ReadAsync(string projectId, CancellationToken cancellationToken) =>
            Task.FromResult(new AuditResultStaleState(false, false, false));
        public Task<string> ReadFilterDataRevisionAsync(string projectId, CancellationToken cancellationToken) => Task.FromResult("0");
    }

    private sealed class EmptyScenarios : IFilterScenarioStore
    {
        public Task ReplaceAllAsync(string projectId, IReadOnlyList<SavedFilterScenario> scenarios, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RemoveAsync(string projectId, SavedFilterScenario scenario, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RenameAsync(string projectId, SavedFilterScenario scenario, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<SavedFilterScenario>> ListAsync(string projectId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SavedFilterScenario>>([]);
    }
}
