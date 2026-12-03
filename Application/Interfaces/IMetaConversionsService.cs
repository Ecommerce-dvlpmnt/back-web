namespace EcommerceBackend.Application.Interfaces;

public interface IMetaConversionsService
{
    /// <summary>
    /// Sends a Purchase event to Meta Conversions API for the specified order if Meta CAPI is enabled
    /// and MetaPurchaseSent is false. Marks MetaPurchaseSent = true upon success.
    /// Never throws exceptions.
    /// </summary>
    Task<bool> TrySendPurchaseForOrderAsync(Guid orderId, CancellationToken cancellationToken = default);
}
