using System;
using System.Collections.Generic;
using System.Linq;
using AutoOrders.Domain;
using AutoOrders.Infrastructure.Entities;

namespace AutoOrders.Infrastructure.Providers
{
    public sealed class EfPriceAvailabilityProvider : IPriceAvailabilityProvider
    {
        private readonly AutoOrdersContext _db;
        public EfPriceAvailabilityProvider(AutoOrdersContext db) { _db = db; }

        public PriceAvailability Get(int supplierId, string ean)
        {
            var sup = _db.Suppliers.Find(supplierId);
            if (sup == null) return null;

            if (sup.Type == SupplierType.PublisherBacklist)
            {
                var price = _db.SupplierCatalog
                               .Where(c => c.SupplierId == supplierId && c.Ean == ean && c.IsActive)
                               .Select(c => (decimal?)c.OfferPrice)
                               .FirstOrDefault() ?? 0m;
                return new PriceAvailability { IsAvailable = true, Price = price, MarginPct = 0.0m};
            }

            var row = _db.SupplierCatalog
                         .Where(c => c.SupplierId == supplierId && c.Ean == ean && c.IsActive)
                         .Select(c => new { c.OfferPrice })
                         .FirstOrDefault();

            if (row == null) return new PriceAvailability { IsAvailable = false, Price = 0m, MarginPct = 0m };
            return new PriceAvailability { IsAvailable = true, Price = row.OfferPrice ?? 0m, MarginPct = 0m };
        }


        public Dictionary<string, PriceAvailability> GetMany(int supplierId, IEnumerable<string> eans)
        {
            throw new System.NotImplementedException();
        }
    }
}
