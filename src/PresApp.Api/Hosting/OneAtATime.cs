namespace PresApp.Api.Hosting;

/// <summary>
/// Work that takes the next number of a counter (Equipment ID, Record No.) runs one request at a time: two at once read the
/// same last number, and the second one failed on the unique index. The app is a single process, so a lock here is enough;
/// the index stays as the last guard.
/// </summary>
public static class OneAtATime
{
    private static readonly SemaphoreSlim EquipmentIds = new(1, 1);
    private static readonly SemaphoreSlim RecordNos = new(1, 1);

    /// <summary>Creating assets.</summary>
    public static Task<T> EquipmentIdsAsync<T>(Func<Task<T>> work, CancellationToken ct) => RunAsync(EquipmentIds, work, ct);

    /// <summary>Printing or saving gate forms.</summary>
    public static Task<T> RecordNosAsync<T>(Func<Task<T>> work, CancellationToken ct) => RunAsync(RecordNos, work, ct);

    private static async Task<T> RunAsync<T>(SemaphoreSlim gate, Func<Task<T>> work, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return await work(); }
        finally { gate.Release(); }
    }
}
