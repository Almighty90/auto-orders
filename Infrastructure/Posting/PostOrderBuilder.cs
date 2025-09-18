using AutoOrders.Domain;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;

namespace AutoOrders.Infrastructure.Posting
{
    public sealed class PostOrderBuilder
    {
        private readonly Func<int, string> _supplierName;
        private readonly Func<int, string> _storeName;
        private readonly Func<int, SupplierType> _supplierType; // z ISupplierDirectory
        private readonly Func<string, int, int, DayOfWeek, int, string> _symbolFactory;
        // (storeName, isoYear, isoWeek, dayOfWeek, supplierId) -> symbol

        private readonly Func<int, string> _sourceTypeFactory;  // na podstawie supplierId

        public PostOrderBuilder(
            Func<int, string> supplierName,
            Func<int, string> storeName,
            Func<int, SupplierType> supplierType,
            Func<string, int, int, DayOfWeek, int, string> symbolFactory = null,   // ⬅ dodany supplierId
            Func<int, string> sourceTypeFactory = null)
        {
            _supplierName = supplierName;
            _storeName = storeName;
            _supplierType = supplierType;
            _symbolFactory = symbolFactory ?? DefaultSymbolFactory;
            _sourceTypeFactory = sourceTypeFactory ?? DefaultSourceTypeFactory;
        }


        public List<PostOrderDto> Build(IEnumerable<SupplierOrder> engineOrders, DateTime? generatedAtUtc = null)
        {
            var list = new List<PostOrderDto>();
            var nowUtc = (generatedAtUtc ?? DateTime.UtcNow);
            IsoWeekHelper.GetIsoYearWeek(nowUtc, out var isoYear, out var isoWeek);

            // Rozbij na: supplierId × storeId
            var flat = new List<Tuple<int /*supplier*/, int /*store*/, SupplierOrderLine, int /*qty*/>>();

            foreach (var ord in engineOrders ?? Enumerable.Empty<SupplierOrder>())
            {
                foreach (var line in ord.Lines)
                {
                    foreach (var kv in line.QtyPerStore)
                    {
                        var qty = kv.Value;
                        if (qty <= 0) continue;
                        flat.Add(Tuple.Create(ord.SupplierId, kv.Key, line, qty));
                    }
                }
            }

            foreach (var g in flat.GroupBy(t => new { SupplierId = t.Item1, StoreId = t.Item2 }))
            {
                var supplierId = g.Key.SupplierId;
                var storeId = g.Key.StoreId;

                var po = new PostOrderDto
                {
                    SupplierName = _supplierName(supplierId) ?? ("Supplier#" + supplierId),
                    StoreName = _storeName(storeId) ?? ("Store#" + storeId),
                    GeneratedAt = nowUtc,
                    Status = "Prepared",
                    SourceType = _sourceTypeFactory(supplierId)
                };
                po.RealizationIsoYear = isoYear;
                po.RealizationIsoWeek = isoWeek;
                po.OrderSymbol = _symbolFactory(po.StoreName, isoYear, isoWeek, DateTime.Today.DayOfWeek, supplierId);


                foreach (var t in g)
                {
                    var line = t.Item3;
                    var qty = t.Item4;
                    // Ceny: zostawiamy UnitPrice (to co jest w koszyku po logice engine’u),
                    // jeśli chcesz – możesz tu wymusić null dla Topki/Nowości.
                    var price = (decimal?)line.UnitPrice;
                    if (price <= 0m) price = null;

                    po.Lines.Add(new PostOrderLineDto
                    {
                        Ean = line.Ean,
                        Title = line.Title,
                        Qty = qty,
                        Price = price
                    });
                }

                // scal identyczne EAN-y w ramach jednego POSTa (gdyby przyszły z kilku linii przez merges)
                po.Lines = po.Lines
                    .GroupBy(x => new { x.Ean, x.Title, x.Price })
                    .Select(gg => new PostOrderLineDto
                    {
                        Ean = gg.Key.Ean,
                        Title = gg.Key.Title,
                        Price = gg.Key.Price,
                        Qty = gg.Sum(x => x.Qty)
                    })
                    .ToList();

                list.Add(po);
            }

            return list;
        }

        private static string DefaultSymbolFactory(string storeName, int isoYear, int isoWeek, DayOfWeek dayOfWeek, int supplierId)
        {
            // przykład: "KASZUBSKA-2025W35-MON-S123"
            var slug = new string((storeName ?? "STORE")
                                  .ToUpperInvariant()
                                  .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
                                  .ToArray())
                                  .Trim('-');

            var dayAbbrev = dayOfWeek.ToString().Substring(0, 3).ToUpperInvariant();

            return $"{slug}-{isoYear}W{isoWeek:D2}-{dayAbbrev}-S{supplierId}";
        }



        private string DefaultSourceTypeFactory(int supplierId)
        {
            var t = _supplierType(supplierId);
            switch (t)
            {
                case SupplierType.WholesalerA:
                case SupplierType.WholesalerB:
                    return "Stable";       // zamówienia stałe (Nowości/Topka) + ew. backlist w tym samym koszyku
                case SupplierType.PublisherBacklist:
                    return "Backlist";     // oferty wydawców
                default:
                    return "NetworkOrders"; // domyślny
            }
        }
    }
}
