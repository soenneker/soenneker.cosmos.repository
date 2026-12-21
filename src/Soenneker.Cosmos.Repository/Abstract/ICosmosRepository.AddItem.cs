using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Cosmos.Repository.Abstract;

/// <summary>
/// Defines add item operations for Cosmos DB documents.
/// </summary>
public partial interface ICosmosRepository<TDocument> where TDocument : class
{
    /// <summary>
    /// Attempts a single create without reading the document or requesting a response body.
    /// Returns true on creation and false on a Cosmos conflict (409). Other failures propagate.
    /// </summary>
    ValueTask<bool> TryAdd(TDocument document, CancellationToken cancellationToken = default);

    /// <summary>
    /// Will throw exception if item id already exists
    /// </summary>
    /// <param name="document">Document to read, persist, or update.</param>
    /// <param name="useQueue">Whether to enqueue the write for background execution instead of awaiting Redis directly.</param>
    /// <param name="excludeResponse">exclude Response returned by the upstream operation.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>Fully qualified Id string (partitionKey:documentId)</returns>
    ValueTask<string> AddItem(TDocument document, bool useQueue = false, bool excludeResponse = false, CancellationToken cancellationToken = default);
}
