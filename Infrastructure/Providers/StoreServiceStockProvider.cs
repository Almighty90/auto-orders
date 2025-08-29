using AutoOrders.Domain;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoOrders.Infrastructure.Providers
{

    // AutoOrders.Infrastructure/Providers/StoreServiceStockProvider.cs
    public sealed class StoreServiceStockProvider : IStoreStockProvider, IDisposable
    {
        private readonly Func<StatesService.StateCheckerServiceSoapClient> _clientFactory;
        private readonly Func<int, string> _storeNameResolver; // NEW

        public StoreServiceStockProvider(Func<int, string> storeNameResolver)
            : this(() => new StatesService.StateCheckerServiceSoapClient(), storeNameResolver) { }

        public StoreServiceStockProvider(Func<StatesService.StateCheckerServiceSoapClient> clientFactory,
                                         Func<int, string> storeNameResolver)
        {
            _clientFactory = clientFactory ?? (() => new StatesService.StateCheckerServiceSoapClient());
            _storeNameResolver = storeNameResolver ?? (_ => null);
        }

        public Dictionary<string, int> GetMany(int storeId, IEnumerable<string> eans)
        {
            var res = new Dictionary<string, int>(StringComparer.Ordinal);
            var list = (eans ?? Array.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
                                                      .Select(s => s.Trim()).Distinct().ToList();
            if (list.Count == 0) return res;

            var storeName = _storeNameResolver(storeId);
            try
            {
                using (var client = _clientFactory())
                {
                    // ← TU PODSTAWIAMY NAZWĘ SKLEPU
                    var items = client.GetItemStatesIsStores(storeName, list.ToArray());

                    foreach (var it in items)
                    {
                        var ean = it?.Ean;
                        if (string.IsNullOrWhiteSpace(ean)) continue;
                        res[ean] = it.Count;
                    }
                    foreach (var e in list) if (!res.ContainsKey(e)) res[e] = 0;
                }
            }
            catch
            {
                foreach (var e in list) res[e] = 0;
            }
            return res;
        }

        public int Get(int storeId, string ean) => GetMany(storeId, new[] { ean }).TryGetValue(ean, out var q) ? q : 0;
        public void Dispose() { }
    }

}
