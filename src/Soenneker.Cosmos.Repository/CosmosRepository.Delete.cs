using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Soenneker.ConcurrentProcessing.Executor;
using Soenneker.Cosmos.RequestOptions;
using Soenneker.Cosmos.Repository.Dtos;
using Soenneker.Documents.Document;
using Soenneker.Dtos.IdPartitionPair;
using Soenneker.Enums.CrudEventTypes;
using Soenneker.Extensions.String;
using Soenneker.Extensions.Task;
using Soenneker.Extensions.ValueTask;
using Soenneker.Utils.Delay;
using Soenneker.Utils.Method;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Cosmos.Repository;

public abstract partial class CosmosRepository<TDocument> where TDocument : Document
{
    public virtual ValueTask DeleteItemIfMatch(CosmosItem<TDocument> item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return DeleteItemIfMatch(GetRequiredId(item.Document), item.ETag, cancellationToken);
    }

    public virtual ValueTask DeleteItem(string entityId, bool useQueue = false,
        CosmosWriteOptions? writeOptions = null, CancellationToken cancellationToken = default)
    {
        EnsureUnconditionalWriteAllowed(writeOptions);
        (string partitionKey, string documentId) = entityId.ToSplitId();

        return DeleteItem(documentId, partitionKey, useQueue, writeOptions, cancellationToken: cancellationToken);
    }

    public virtual ValueTask DeleteItemIfMatch(string entityId, string expectedETag, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedETag);
        (string partitionKey, string documentId) = entityId.ToSplitId();
        return DeleteItemIfMatch(documentId, partitionKey, expectedETag, cancellationToken);
    }

    public virtual async ValueTask DeleteAll(double? delayMs = null, bool useQueue = false,
        CosmosWriteOptions? writeOptions = null, CancellationToken cancellationToken = default)
    {
        EnsureUnconditionalWriteAllowed(writeOptions);
        Logger.LogWarning("-- COSMOS: {method} ({type}) w/ {delayMs}ms delay between docs", MethodUtil.Get(), typeof(TDocument).Name,
            delayMs.GetValueOrDefault());

        List<IdPartitionPair> ids = await GetAllIds(delayMs, cancellationToken: cancellationToken)
            .NoSync();

        await DeleteIds(ids, delayMs, useQueue, writeOptions, cancellationToken: cancellationToken)
            .NoSync();

        if (Logger.IsEnabled(LogLevel.Debug))
            Logger.LogDebug("-- COSMOS: Finished {method} ({type})", MethodUtil.Get(), typeof(TDocument).Name);
    }

    public async ValueTask DeleteItems(IQueryable<TDocument> query, double? delayMs = null, bool useQueue = false,
        CosmosWriteOptions? writeOptions = null, CancellationToken cancellationToken = default)
    {
        EnsureUnconditionalWriteAllowed(writeOptions);
        if (_log && Logger.IsEnabled(LogLevel.Warning))
            Logger.LogWarning("-- COSMOS: {method} ({type})", MethodUtil.Get(), typeof(TDocument).Name);

        List<IdPartitionPair> ids = await GetIds(query, delayMs, cancellationToken)
            .NoSync();

        await DeleteIds(ids, delayMs, useQueue, writeOptions, cancellationToken: cancellationToken)
            .NoSync();
    }

    public async ValueTask DeleteItemsParallel(IQueryable<TDocument> query, int maxConcurrency, double? delayMs = null,
        CosmosWriteOptions? writeOptions = null, CancellationToken cancellationToken = default)
    {
        EnsureUnconditionalWriteAllowed(writeOptions);
        if (_log && Logger.IsEnabled(LogLevel.Warning))
            Logger.LogWarning("-- COSMOS: {method} ({type})", MethodUtil.Get(), typeof(TDocument).Name);

        List<IdPartitionPair> ids = await GetIds(query, delayMs, cancellationToken)
            .NoSync();

        await DeleteIdsParallel(ids, maxConcurrency, writeOptions, cancellationToken: cancellationToken)
            .NoSync();
    }

    public virtual ValueTask DeleteIds(List<IdPartitionPair> ids, double? delayMs = null, bool useQueue = false,
        CosmosWriteOptions? writeOptions = null, CancellationToken cancellationToken = default)
    {
        EnsureUnconditionalWriteAllowed(writeOptions);
        return DeleteIdsCore(ids, null, delayMs, useQueue, cancellationToken);
    }

    public virtual ValueTask DeleteIdsIfMatch(List<IdPartitionPair> ids, IReadOnlyDictionary<string, string> expectedETags,
        double? delayMs = null, CancellationToken cancellationToken = default)
    {
        ValidateDeleteExpectedETags(ids, expectedETags);
        return DeleteIdsCore(ids, expectedETags, delayMs, useQueue: false, cancellationToken: cancellationToken);
    }

    private async ValueTask DeleteIdsCore(List<IdPartitionPair> ids, IReadOnlyDictionary<string, string>? expectedETags, double? delayMs,
        bool useQueue, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return;

        if (_log && Logger.IsEnabled(LogLevel.Debug))
        {
            Logger.LogDebug("-- COSMOS: {method} ({type}) w/ {delayMs}ms delay between docs", MethodUtil.Get(), typeof(TDocument).Name,
                delayMs.GetValueOrDefault());
        }

        TimeSpan? delay = delayMs.HasValue ? TimeSpan.FromMilliseconds(delayMs.Value) : null;

        Microsoft.Azure.Cosmos.Container container = await Container(cancellationToken)
            .NoSync();

        foreach (IdPartitionPair id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? expectedETag = expectedETags is null ? null : GetDeleteExpectedETag(expectedETags, id.Id.AddPartitionKey(id.PartitionKey));

            await DeleteItemWithContainerCore(container, id.Id, id.PartitionKey, expectedETag, useQueue, cancellationToken)
                .NoSync();

            if (delay.HasValue)
                await DelayUtil.Delay(delay.Value, null, cancellationToken)
                               .NoSync();
        }

        if (_log && Logger.IsEnabled(LogLevel.Debug))
        {
            Logger.LogDebug("-- COSMOS: Finished {method} ({type})", MethodUtil.Get(), typeof(TDocument).Name);
        }
    }

    public virtual ValueTask DeleteIdsParallel(List<IdPartitionPair> ids, int maxConcurrency,
        CosmosWriteOptions? writeOptions = null, CancellationToken cancellationToken = default)
    {
        EnsureUnconditionalWriteAllowed(writeOptions);
        return DeleteIdsParallelCore(ids, null, maxConcurrency, cancellationToken);
    }

    public virtual ValueTask DeleteIdsParallelIfMatch(List<IdPartitionPair> ids, IReadOnlyDictionary<string, string> expectedETags,
        int maxConcurrency, CancellationToken cancellationToken = default)
    {
        ValidateDeleteExpectedETags(ids, expectedETags);
        return DeleteIdsParallelCore(ids, expectedETags, maxConcurrency, cancellationToken);
    }

    private async ValueTask DeleteIdsParallelCore(List<IdPartitionPair> ids, IReadOnlyDictionary<string, string>? expectedETags,
        int maxConcurrency, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrency, 1);
        if (ids.Count == 0)
            return;

        if (_log && Logger.IsEnabled(LogLevel.Debug))
            Logger.LogDebug("-- COSMOS: {method} ({type})", MethodUtil.Get(), typeof(TDocument).Name);

        var executor = new ConcurrentProcessingExecutor(maxConcurrency, Logger);

        Microsoft.Azure.Cosmos.Container container = await Container(cancellationToken)
            .NoSync();

        await executor.Execute(ids, async (id, ct) =>
                      {
                          ct.ThrowIfCancellationRequested();

                          string? expectedETag = expectedETags is null ? null : GetDeleteExpectedETag(expectedETags, id.Id.AddPartitionKey(id.PartitionKey));

                          await DeleteItemWithContainerCore(container, id.Id, id.PartitionKey, expectedETag, useQueue: false, ct)
                              .NoSync();
                      }, cancellationToken)
                      .NoSync();

        if (_log && Logger.IsEnabled(LogLevel.Debug))
            Logger.LogDebug("-- COSMOS: Finished {method} ({type})", MethodUtil.Get(), typeof(TDocument).Name);
    }

    /// <summary>
    /// Deletes an item using an already-resolved Cosmos DB container.
    /// </summary>
    /// <param name="container">The container containing the item.</param>
    /// <param name="documentId">The document identifier.</param>
    /// <param name="partitionKey">The partition key.</param>
    /// <param name="useQueue">Whether to enqueue the delete operation.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <param name="writeOptions">Can require ETags for this call. Null, empty, or false cannot disable the repository ETag requirement.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public virtual async ValueTask DeleteItemWithContainer(Microsoft.Azure.Cosmos.Container container, string documentId, string partitionKey, bool useQueue = false,
        CosmosWriteOptions? writeOptions = null, CancellationToken ct = default)
    {
        EnsureUnconditionalWriteAllowed(writeOptions);
        await DeleteItemWithContainerCore(container, documentId, partitionKey, null, useQueue, ct).NoSync();
    }

    private async ValueTask DeleteItemWithContainerCore(Microsoft.Azure.Cosmos.Container container, string documentId, string partitionKey,
        string? expectedETag, bool useQueue, CancellationToken ct)
    {
        if (_log && Logger.IsEnabled(LogLevel.Debug))
        {
            Logger.LogDebug("-- COSMOS: {method} ({type}): DocID: {documentId}, PartitionKey: {partitionKey}", MethodUtil.Get(), typeof(TDocument).Name,
                documentId, partitionKey);
        }

        var pk = new PartitionKey(partitionKey);
        ItemRequestOptions options = expectedETag is null
            ? CosmosRequestOptions.ExcludeResponse
            : new ItemRequestOptions {EnableContentResponseOnWrite = false, IfMatchEtag = expectedETag};

        // Only compute entityId if we will audit
        bool auditEnabled = AuditEnabled;
        string entityId = auditEnabled ? documentId.AddPartitionKey(partitionKey) : string.Empty;

        if (useQueue)
        {
            await _backgroundQueue.QueueValueTask(
                                      (Self: this, Container: container, DocumentId: documentId, Pk: pk, Options: options, AuditEnabled: auditEnabled,
                                          EntityId: entityId), static async (s, token) =>
                                      {
                                          using ResponseMessage resp = await s.Container.DeleteItemStreamAsync(s.DocumentId, s.Pk, s.Options, token)
                                                                              .NoSync();

                                          // Decide your semantics:
                                          // - If deleting a missing doc is "fine", ignore 404.
                                          // - Otherwise, call EnsureSuccessStatusCode().
                                          bool deleted = resp.StatusCode != System.Net.HttpStatusCode.NotFound;
                                          if (deleted)
                                              resp.EnsureSuccessStatusCode();

                                          if (s.AuditEnabled && deleted)
                                          {
                                              await s.Self.CreateAuditItem(CrudEventType.Delete, s.EntityId, cancellationToken: token)
                                                     .NoSync();
                                          }
                                      }, ct)
                                  .NoSync();

            return;
        }

        using ResponseMessage resp2 = await container.DeleteItemStreamAsync(documentId, pk, options, ct)
                                                     .NoSync();

        bool wasDeleted = resp2.StatusCode != System.Net.HttpStatusCode.NotFound;
        if (wasDeleted)
            resp2.EnsureSuccessStatusCode();

        if (auditEnabled && wasDeleted)
            await CreateAuditItem(CrudEventType.Delete, entityId, cancellationToken: ct)
                .NoSync();
    }

    public virtual async ValueTask DeleteItem(string documentId, string partitionKey, bool useQueue = false,
        CosmosWriteOptions? writeOptions = null, CancellationToken cancellationToken = default)
    {
        EnsureUnconditionalWriteAllowed(writeOptions);
        Microsoft.Azure.Cosmos.Container container = await Container(cancellationToken).NoSync();

        await DeleteItemWithContainer(container, documentId, partitionKey, useQueue, writeOptions, ct: cancellationToken).NoSync();
    }

    public virtual async ValueTask DeleteItemIfMatch(string documentId, string partitionKey, string expectedETag,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedETag);
        Microsoft.Azure.Cosmos.Container container = await Container(cancellationToken).NoSync();
        await DeleteItemWithContainerCore(container, documentId, partitionKey, expectedETag, useQueue: false, ct: cancellationToken).NoSync();
    }

    private static void ValidateDeleteExpectedETags(List<IdPartitionPair> ids, IReadOnlyDictionary<string, string> expectedETags)
    {
        ArgumentNullException.ThrowIfNull(expectedETags);

        for (var i = 0; i < ids.Count; i++)
        {
            IdPartitionPair id = ids[i];
            GetDeleteExpectedETag(expectedETags, id.Id.AddPartitionKey(id.PartitionKey));
        }
    }

    private static string? GetDeleteExpectedETag(IReadOnlyDictionary<string, string>? expectedETags, string id)
    {
        if (expectedETags is null)
            return null;

        if (expectedETags.TryGetValue(id, out string? expectedETag))
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(expectedETag);
            return expectedETag;
        }

        throw new KeyNotFoundException($"No expected ETag was supplied for document '{id}'.");
    }

    public virtual async ValueTask DeleteCreatedAtBetween(DateTimeOffset startAt, DateTimeOffset endAt,
        CosmosWriteOptions? writeOptions = null, CancellationToken cancellationToken = default)
    {
        EnsureUnconditionalWriteAllowed(writeOptions);
        Microsoft.Azure.Cosmos.Container container = await Container(cancellationToken)
            .NoSync();

        QueryDefinition q = new QueryDefinition("SELECT VALUE { id: c.id, partitionKey: c.partitionKey } FROM c WHERE c.createdAt >= @s AND c.createdAt <= @e")
                            .WithParameter("@s", startAt)
                            .WithParameter("@e", endAt);

        using FeedIterator<IdPartitionPair> it = container.GetItemQueryIterator<IdPartitionPair>(q, requestOptions: DefaultReadOptions?.ToQueryRequestOptions());

        var ids = new List<IdPartitionPair>(256);

        while (it.HasMoreResults)
        {
            FeedResponse<IdPartitionPair> page = await it.ReadNextAsync(cancellationToken)
                                                         .NoSync();
            ids.EnsureCapacity(ids.Count + page.Count);

            foreach (IdPartitionPair p in page)
            {
                ids.Add(p);
            }
        }

        await DeleteIdsBatched(ids, 100, writeOptions, cancellationToken: cancellationToken)
            .NoSync();
    }

    /// <summary>
    /// Deletes items in transactional batches grouped by partition key.
    /// </summary>
    /// <param name="ids">The document and partition-key pairs to delete.</param>
    /// <param name="batchSize">The maximum number of deletes in each batch.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="writeOptions">Can require ETags for this call. Null, empty, or false cannot disable the repository ETag requirement.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public virtual async ValueTask DeleteIdsBatched(List<IdPartitionPair> ids, int batchSize = 100,
        CosmosWriteOptions? writeOptions = null, CancellationToken cancellationToken = default)
    {
        EnsureUnconditionalWriteAllowed(writeOptions);
        if (ids.Count == 0)
            return;

        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize));

        batchSize = Math.Min(batchSize, 100);

        Microsoft.Azure.Cosmos.Container container = await Container(cancellationToken)
            .NoSync();

        int[] next = ArrayPool<int>.Shared.Rent(ids.Count);
        try
        {
            var groups = GroupDeleteIds(ids, out string[] documentIds, next);
            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PartitionKey pk = new(group.Key);
                int index = group.Value.First;
                while (index >= 0)
                {
                    TransactionalBatch batch = container.CreateTransactionalBatch(pk);
                    for (int i = 0; i < batchSize && index >= 0; i++)
                    {
                        batch = batch.DeleteItem(documentIds[index]);
                        index = next[index];
                    }

                    await ExecuteDeleteBatch(batch, cancellationToken).NoSync();
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(next);
        }
    }

    private static Dictionary<string, (int First, int Last)> GroupDeleteIds(List<IdPartitionPair> ids, out string[] documentIds, int[] next)
    {
        // Snapshot the IDs before the first write. Each partition links indices in input order.
        var groups = new Dictionary<string, (int First, int Last)>(Math.Min(ids.Count, 256), StringComparer.Ordinal);
        documentIds = new string[ids.Count];
        int index = 0;
        foreach (IdPartitionPair pair in CollectionsMarshal.AsSpan(ids))
        {
            ref var group = ref CollectionsMarshal.GetValueRefOrAddDefault(groups, pair.PartitionKey, out bool found);
            if (found)
                next[group.Last] = index;
            else
                group.First = index;

            group.Last = index;
            documentIds[index] = pair.Id;
            next[index++] = -1;
        }

        return groups;
    }

    private static async ValueTask ExecuteDeleteBatch(TransactionalBatch batch, CancellationToken cancellationToken)
    {
        using TransactionalBatchResponse resp = await batch.ExecuteAsync(cancellationToken)
                                                           .NoSync();

        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Cosmos transactional delete failed with status {(int)resp.StatusCode} ({resp.StatusCode}). {resp.ErrorMessage} Diagnostics: {resp.Diagnostics}");
        }
    }
}
