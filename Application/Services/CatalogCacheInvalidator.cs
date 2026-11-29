using Microsoft.Extensions.Primitives;

namespace EcommerceBackend.Application.Services;

public interface ICatalogCacheInvalidator
{
    IChangeToken GetChangeToken();
    void InvalidateAll();
}

public sealed class CatalogCacheInvalidator : ICatalogCacheInvalidator
{
    private readonly object _lock = new();
    private CancellationTokenSource _cts = new();

    public IChangeToken GetChangeToken()
    {
        lock (_lock)
        {
            return new CancellationChangeToken(_cts.Token);
        }
    }

    public void InvalidateAll()
    {
        CancellationTokenSource oldCts;
        lock (_lock)
        {
            oldCts = _cts;
            _cts = new CancellationTokenSource();
        }

        try
        {
            oldCts.Cancel();
        }
        finally
        {
            oldCts.Dispose();
        }
    }
}
