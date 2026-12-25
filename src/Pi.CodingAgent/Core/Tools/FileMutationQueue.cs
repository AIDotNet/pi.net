namespace Pi.CodingAgent.Core.Tools;

/// <summary>
/// Serializes file mutation operations targeting the same file. Port of
/// <c>core/tools/file-mutation-queue.ts</c>. Operations for different files still run in parallel.
/// </summary>
/// <remarks>
/// <para>
/// The TS keeps a <c>Map&lt;string, Promise&lt;void&gt;&gt;</c> of per-file promise chains plus a
/// serial <c>registrationQueue</c> that makes each registration (key lookup + chain append) atomic
/// with respect to the others. The port keeps the same shape; the dictionary and the registration
/// pointer are guarded by a lock because .NET callers are multi-threaded where the TS event loop
/// was single-threaded.
/// </para>
/// <para>
/// The queue key is the TS <c>realpath(resolve(filePath))</c>: <see cref="Path.GetFullPath(string)"/>
/// covers the normalization half and <see cref="File.ResolveLinkTarget(string, bool)"/> resolves a
/// final symlink. Node reports a missing path as <c>ENOENT</c> and falls back to the resolved path;
/// the .NET probe answers null instead of throwing, which lands on the same fallback.
/// </para>
/// </remarks>
public static class FileMutationQueue
{
    private static readonly Dictionary<string, Task> FileMutationQueues = new();
    private static readonly object Lock = new();
    private static Task _registrationQueue = Task.CompletedTask;

    /// <summary>The TS <c>withFileMutationQueue(filePath, fn)</c>.</summary>
    public static Task<T> WithFileMutationQueueAsync<T>(string filePath, Func<Task<T>> fn) =>
        WithFileMutationQueuesAsync([filePath], fn);

    /// <summary>
    /// 在多个候选路径拼写上同时串行化修改操作（上游 1.11.0 <c>withFileMutationQueues</c>）：
    /// 首项按原样求键，其余候选拼写解析失败时回落词法键而不让整个操作失败。
    /// </summary>
    public static async Task<T> WithFileMutationQueuesAsync<T>(IReadOnlyList<string> filePaths, Func<Task<T>> fn)
    {
        Task<(IReadOnlyList<string> Keys, Task CurrentQueue, Task ChainedQueue, Action ReleaseNext)> registration;
        lock (Lock)
        {
            registration = _registrationQueue
                .ContinueWith(_ => RegisterManyAsync(filePaths), TaskScheduler.Default)
                .Unwrap();
            // Swallow registration failures so one bad key cannot break the chain for later callers
            // (the TS does the same with `then(() => undefined, () => undefined)`).
            _registrationQueue = registration.ContinueWith(static _ => { }, TaskScheduler.Default);
        }

        var (keys, currentQueue, chainedQueue, releaseNext) = await registration.ConfigureAwait(false);
        await currentQueue.ConfigureAwait(false);
        try
        {
            return await fn().ConfigureAwait(false);
        }
        finally
        {
            releaseNext();
            lock (Lock)
            {
                foreach (var key in keys)
                {
                    if (FileMutationQueues.TryGetValue(key, out var queued) && ReferenceEquals(queued, chainedQueue))
                    {
                        FileMutationQueues.Remove(key);
                    }
                }
            }
        }
    }

    private static async Task<(IReadOnlyList<string> Keys, Task CurrentQueue, Task ChainedQueue, Action ReleaseNext)> RegisterManyAsync(
        IReadOnlyList<string> filePaths)
    {
        var keyList = new List<string>(filePaths.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < filePaths.Count; i++)
        {
            var filePath = filePaths[i];
            string key;
            if (i == 0)
            {
                key = await GetMutationQueueKeyAsync(filePath).ConfigureAwait(false);
            }
            else
            {
                try
                {
                    key = await GetMutationQueueKeyAsync(filePath).ConfigureAwait(false);
                }
                catch
                {
                    key = Utils.Paths.GetPathComparisonKey(Path.GetFullPath(filePath));
                }
            }

            if (seen.Add(key))
            {
                keyList.Add(key);
            }
        }

        var nextTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task currentQueue;
        Task chainedQueue;
        lock (Lock)
        {
            var currentQueues = keyList
                .Select(key => FileMutationQueues.TryGetValue(key, out var queued) ? queued : Task.CompletedTask)
                .ToArray();
            currentQueue = currentQueues.Length == 1 ? currentQueues[0] : Task.WhenAll(currentQueues);
            chainedQueue = currentQueue
                .ContinueWith(_ => nextTcs.Task, TaskScheduler.Default)
                .Unwrap();
            foreach (var key in keyList)
            {
                FileMutationQueues[key] = chainedQueue;
            }
        }

        return (keyList, currentQueue, chainedQueue, () => nextTcs.SetResult());
    }

    private static Task<string> GetMutationQueueKeyAsync(string filePath)
    {
        var resolvedPath = Path.GetFullPath(filePath);
        try
        {
            var canonicalPath = Utils.Paths.CanonicalizePath(resolvedPath);
            return Task.FromResult(Utils.Paths.GetPathComparisonKey(canonicalPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Task.FromResult(Utils.Paths.GetPathComparisonKey(resolvedPath));
        }
    }
}
