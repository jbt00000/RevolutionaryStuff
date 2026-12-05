namespace RevolutionaryStuff.Core.Services.Tenant;

public interface ITenantIdEnumerator
{
    Task<IList<string>> GetTenantIdsAsync();

    Task ForEachScopedTenantAsync(Func<ExecuteArgs, Task> executeAsync);

    Task ForEachScopedTenantAsync(Func<ExecuteArgs, Task> executeAsync, IEnumerable<string> tenantIds);

    record ExecuteArgs(IServiceProvider ServiceProvider, string TenantId);
}
