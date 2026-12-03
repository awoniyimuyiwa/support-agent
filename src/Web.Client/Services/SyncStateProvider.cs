namespace Web.Client.Services;

public class SyncStateProvider
{
    public event Func<Task>? OnSyncCompleted;

    public event Func<Task>? OnSyncRequested;

    public async Task NotifyCompleted()
    {
        if (OnSyncCompleted is null) return;

        // Cleanly invoke and await all attached async page handlers sequentially
        foreach (Func<Task> handler in OnSyncCompleted.GetInvocationList().Cast<Func<Task>>())
        {
            await handler();
        }
    }

    public async Task RequestSync()
    {
        if (OnSyncRequested is null) return;

        foreach (Func<Task> handler in OnSyncRequested.GetInvocationList().Cast<Func<Task>>())
        {
            await handler();
        }
    }
}
