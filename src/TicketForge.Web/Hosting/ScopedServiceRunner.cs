namespace TicketForge.Web.Hosting;

/// <summary>
/// Runs work against a fresh DI scope. Interactive Blazor components live for the whole circuit, so
/// resolving a scoped DbContext directly would keep one context (and its stale change tracker) alive for
/// minutes. Each UI action gets its own short-lived unit of work instead.
/// </summary>
public sealed class ScopedServiceRunner(IServiceScopeFactory scopeFactory)
{
    public async Task<TResult> RunAsync<TService, TResult>(Func<TService, Task<TResult>> work)
        where TService : notnull
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var scope = scopeFactory.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<TService>());
    }
}
