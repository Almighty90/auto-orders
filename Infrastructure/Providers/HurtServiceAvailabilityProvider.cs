using AutoOrders.Domain;
using IndexDBApi;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;

namespace AutoOrders.Infrastructure.Providers
{
    public class HurtServiceAvailabilityProvider : IPriceAvailabilityProvider
    {
        private readonly int _minQtyThreshold;
        private readonly Func<HurtService.HurtServiceSoapClient> _clientFactory;

        // funkcja: SupplierId -> NAZWA magazynu/dostawcy (np. "Platon", "Ateneum", "Wydawnictwo Znak")
        private readonly Func<int, string> _resolveWarehouseName;

        // prosty cache rabatów: klucz "Warehouse|Publisher" -> Discount%
        private readonly Dictionary<string, decimal> _discountCache =
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        private readonly decimal _fallbackDiscountPct = 30m;

        /// <summary>
        /// Domyślny konstruktor – wymaga podania resolvera nazw hurtowni (np. id => db.Suppliers.Find(id).Name).
        /// </summary>
        public HurtServiceAvailabilityProvider(Func<int, string> resolveWarehouseName)
            : this(resolveWarehouseName,
                   new Func<HurtService.HurtServiceSoapClient>(() => new HurtService.HurtServiceSoapClient()),
                   ReadThresholdFromConfig("HurtService.MinQtyThreshold", 50))
        { }

        public HurtServiceAvailabilityProvider(
            Func<int, string> resolveWarehouseName,
            Func<HurtService.HurtServiceSoapClient> clientFactory,
            int minQtyThreshold)
        {
            if (resolveWarehouseName == null) throw new ArgumentNullException("resolveWarehouseName");
            _resolveWarehouseName = resolveWarehouseName;

            _clientFactory = clientFactory ?? (new Func<HurtService.HurtServiceSoapClient>(() => new HurtService.HurtServiceSoapClient()));
            _minQtyThreshold = minQtyThreshold;
        }

        public PriceAvailability Get(int supplierId, string ean)
        {
            var dict = GetMany(supplierId, new[] { ean });
            PriceAvailability pa;
            return dict.TryGetValue(ean, out pa) ? pa : new PriceAvailability { IsAvailable = false, Price = 0m, MarginPct = 0m };
        }

        public Dictionary<string, PriceAvailability> GetMany(int supplierId, IEnumerable<string> eans)
        {
            var result = new Dictionary<string, PriceAvailability>(StringComparer.Ordinal);

            var list = (eans ?? new string[0])
                       .Where(e => !string.IsNullOrWhiteSpace(e))
                       .Select(e => e.Trim())
                       .Distinct(StringComparer.Ordinal)
                       .ToList();

            if (list.Count == 0)
                return result;

            // >>> TU: nazwa hurtowni z API/DB (po wcześniejszym syncu Suppliers)
            var warehouseName = _resolveWarehouseName(supplierId);
            if (string.IsNullOrWhiteSpace(warehouseName))
            {
                // nic nie wiemy o tym supplierId – zwróć „niedostępny”, by silnik zrobił fallback
                foreach (var e in list)
                    result[e] = new PriceAvailability { IsAvailable = false, Price = 0m, MarginPct = 0m };
                return result;
            }

            try
            {
                using (var client = _clientFactory())
                {
                    // 1) Dostępność per EAN per magazyn
                    var availArr = client.GetWarehousesAvailability(list.ToArray());
                    if (availArr == null) availArr = new HurtService.StockAvailability[0];

                    var byEanWarehouseQty = availArr
                        .Where(x => x != null && !string.IsNullOrWhiteSpace(x.Ean) && !string.IsNullOrWhiteSpace(x.Name))
                        .GroupBy(x => x.Ean, StringComparer.Ordinal)
                        .ToDictionary(
                            g => g.Key,
                            g => g.ToDictionary(y => y.Name, y => y.Quantity, StringComparer.OrdinalIgnoreCase),
                            StringComparer.Ordinal
                        );

                    // 2) Indeksy: wydawca + cena detaliczna
                    var indexMap = LoadIndexBatch(list); // EAN -> (publisher, retail)

                    // 3) Złóż wynik
                    foreach (var ean in list)
                    {
#if DEBUG
#endif
                        int qty = 0;
                        Dictionary<string, int> perWh;
                        if (byEanWarehouseQty.TryGetValue(ean, out perWh))
                        {
                            int q;
                            if (perWh.TryGetValue(warehouseName, out q)) qty = q;
                        }

                        bool isAvailable = qty > _minQtyThreshold;

                        string publisher = null;
                        decimal retail = 0m;
                        Tuple<string, decimal> idx;
                        if (indexMap.TryGetValue(ean, out idx))
                        {
                            publisher = idx.Item1;
                            retail = idx.Item2;
                        }

                        decimal purchase = 0m;
                        decimal marginPct = 0m;

                        if (retail > 0m && !string.IsNullOrWhiteSpace(publisher))
                        {
                            var discount = GetPublisherDiscountCached(client, warehouseName, publisher);
                            purchase = retail * (100m - discount) / 100m;      // cena zakupu
                            if (retail > 0m) marginPct = (retail - purchase) / retail;
                        }

                        result[ean] = new PriceAvailability
                        {
                            IsAvailable = isAvailable,
                            Price = purchase,
                            MarginPct = marginPct
                        };
                    }
                }
            }
            catch
            {
                // fallback – oznacz jako niedostępne
                foreach (var e in list)
                    result[e] = new PriceAvailability { IsAvailable = false, Price = 0m, MarginPct = 0m };
            }

            return result;
        }

        // ---- helpers ----

        // Zwraca: EAN -> (publisher, retailPrice)
        private Dictionary<string, Tuple<string, decimal>> LoadIndexBatch(List<string> eans)
        {
            var map = new Dictionary<string, Tuple<string, decimal>>(StringComparer.Ordinal);
            try
            {
                var api = new BookdbApi();
                var idxs = api.GetIndexes(eans);
                if (idxs != null)
                {
                    foreach (var i in idxs)
                    {
                        if (i == null) continue;
                        var ean = i.Ean; // dopasuj do właściwego pola w Twojej bibliotece
                        if (string.IsNullOrWhiteSpace(ean)) continue;

                        var publisher = i.Publisher;
                        var retail = i.RetailPrice;
                        map[ean] = new Tuple<string, decimal>(publisher, retail);
                    }
                }
            }
            catch
            {
                // brak indeksu – mapa pozostaje częściowo pusta
            }
            return map;
        }

        private decimal GetPublisherDiscountCached(HurtService.HurtServiceSoapClient client, string warehouseName, string publisher)
        {
            if (string.IsNullOrWhiteSpace(warehouseName) || string.IsNullOrWhiteSpace(publisher))
                return _fallbackDiscountPct;

            var key = warehouseName + "|" + publisher;
            decimal d;
            if (_discountCache.TryGetValue(key, out d))
                return d;

            try
            {
                var items = client.GetPublisherDiscounts(publisher);
                var hit = items
                          .FirstOrDefault(x => x != null && string.Equals(x.Warehouse, warehouseName, StringComparison.OrdinalIgnoreCase));

                var discount = hit?.Discount > 0 ? hit.Discount : _fallbackDiscountPct;

                if (discount < 0m) discount = 0m;
                if (discount > 90m) discount = 90m;

                _discountCache[key] = discount;
                return discount;
            }
            catch
            {
                return _fallbackDiscountPct;
            }
        }

        private static int ReadThresholdFromConfig(string key, int def)
        {
            int v;
            if (int.TryParse(ConfigurationManager.AppSettings[key], out v)) return v;
            return def;
        }
    }
}
