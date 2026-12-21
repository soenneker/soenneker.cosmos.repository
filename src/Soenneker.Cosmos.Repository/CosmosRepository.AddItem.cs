using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Soenneker.Cosmos.RequestOptions;
using Soenneker.Documents.Document;
using Soenneker.Enums.CrudEventTypes;
using Soenneker.Json.OptionsCollection;
using Soenneker.Extensions.String;
using Soenneker.Extensions.Task;
using Soenneker.Extensions.ValueTask;
using Soenneker.Utils.Method;
using System;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Cosmos.Repository;

public abstract partial class CosmosRepository<TDocument> where TDocument : Document
{
    public virtual async ValueTask<bool> TryAdd(TDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document is Soenneker.Documents.Audit.AuditDocument)
            throw new NotSupportedException("Audit records may not be added explicitly.");

        if (document.PartitionKey.IsNullOrWhiteSpace() || document.DocumentId.IsNullOrWhiteSpace())
            throw new InvalidOperationException("DocumentId and PartitionKey must be present before storing a document.");

        Microsoft.Azure.Cosmos.Container container = await Container(cancellationToken).NoSync();
        using (MemoryStream content = _memoryStreamUtil.GetSync(cancellationToken))
        {
            JsonSerializer.Serialize(content, document, _jsonOptions.GetTypeInfo(typeof(TDocument)));
            content.Position = 0;

            using ResponseMessage response = await container.CreateItemStreamAsync(content, new PartitionKey(document.PartitionKey),
                CosmosRequestOptions.ExcludeResponse, cancellationToken).NoSync();

            if (response.StatusCode == HttpStatusCode.Conflict)
                return false;

            response.EnsureSuccessStatusCode();
        }

        if (AuditEnabled)
            await CreateAuditItem(CrudEventType.Create, document.Id!, document, cancellationToken).NoSync();

        return true;
    }

    public virtual ValueTask<string> AddItem(TDocument document, bool useQueue = false, bool excludeResponse = false,
        CancellationToken cancellationToken = default)
    {
        if (_log && Logger.IsEnabled(LogLevel.Debug))
        {
            Logger.LogDebug("-- COSMOS: {method} ({type}): {id}", MethodUtil.Get(), typeof(TDocument).Name, document.Id);
        }

        return InternalAddItem(document, useQueue, excludeResponse, cancellationToken);
    }

    private async ValueTask<string> InternalAddItem(TDocument document, bool useQueue, bool excludeResponse, CancellationToken cancellationToken)
    {
        Microsoft.Azure.Cosmos.Container container = await Container(cancellationToken)
            .NoSync();

        return await InternalAddItemWithContainer(document, container, useQueue, excludeResponse, cancellationToken);
    }

    private async ValueTask<string> InternalAddItemWithContainer(TDocument document, Microsoft.Azure.Cosmos.Container container, bool useQueue,
        bool excludeResponse, CancellationToken cancellationToken)
    {
        if (document.PartitionKey.IsNullOrWhiteSpace() || document.DocumentId.IsNullOrWhiteSpace())
            throw new InvalidOperationException("DocumentId and PartitionKey must be present before storing a document.");

        string id = document.Id!;
        string partitionKeyValue = document.PartitionKey!;

        ItemRequestOptions? options = excludeResponse ? CosmosRequestOptions.ExcludeResponse : null;

        if (useQueue)
        {
            // Snapshot everything we need up-front (no capturing document in the queued work item)
            string pk = partitionKeyValue;
            byte[] json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(document, _jsonOptions.GetTypeInfo(typeof(TDocument)));
            var partitionKey = new PartitionKey(pk);
            bool auditEnabled = AuditEnabled;

            await _backgroundQueue.QueueValueTask(
                                      (Self: this, Container: container, PartitionKey: partitionKey, Json: json, Options: options,
                                          AuditEnabled: auditEnabled, Id: id), static async (s, token) =>
                                      {
                                          using var ms = new MemoryStream(s.Json, writable: false);

                                          using ResponseMessage resp = await s.Container.CreateItemStreamAsync(ms, s.PartitionKey, s.Options, token)
                                                                              .NoSync();

                                          resp.EnsureSuccessStatusCode();

                                          if (s.AuditEnabled)
                                          {
                                              await s.Self.CreateAuditItemFromUtf8(CrudEventType.Create, s.Id, s.Json, token)
                                                     .NoSync();
                                          }
                                      }, cancellationToken)
                                  .NoSync();

            return id;
        }

        await container.CreateItemAsync(document, new PartitionKey(partitionKeyValue), options, cancellationToken)
                       .NoSync();

        if (AuditEnabled)
            await CreateAuditItem(CrudEventType.Create, id, document, cancellationToken)
                .NoSync();

        return id;
    }
}
