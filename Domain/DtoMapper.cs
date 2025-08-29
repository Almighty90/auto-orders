// AutoOrders.Infrastructure/Import/DtoMapper.cs
using System.Collections.Generic;
using System.Linq;
using AutoOrders.Domain;
using AutoOrders.Infrastructure.Entities;

namespace AutoOrders.Infrastructure.Import
{
    public static class DtoMapper
    {
        public static IEnumerable<StableDemand> ToStableDemands(AutoOrdersContext db, int listId, StableSource source, int storeIdForDemo = 1, int qtyDefault = 1)
        {
            var items = db.InputListItems.Where(i => i.ListId == listId).ToList();
            foreach (var it in items)
            {
                yield return new StableDemand
                {
                    StoreId = storeIdForDemo,
                    Ean = it.Ean,
                    Qty = qtyDefault,
                    Source = source,
                    IsOverlapWithBacklist = IsOverlap(db, it.Ean, out int backId),
                    BacklistSupplierId = backId == 0 ? (int?)null : backId
                };
            }
        }

        private static bool IsOverlap(AutoOrdersContext db, string ean, out int backlistSupplierId)
        {
            var sc = db.SupplierCatalog.FirstOrDefault(x => x.Ean == ean && x.Supplier.Type == SupplierType.PublisherBacklist);
            backlistSupplierId = sc?.SupplierId ?? 0;
            return backlistSupplierId != 0;
        }

        public static IEnumerable<BacklistEntry> ToBacklistEntries(AutoOrdersContext db, IEnumerable<int> offerListIds)
        {
            var q = from i in db.InputListItems
                    join l in db.InputLists on i.ListId equals l.ListId
                    join s in db.Suppliers on
                        (l.Name.Contains("MUZA") ? "MUZA" :
                         l.Name.Contains("ZNAK") ? "ZNAK" :
                         l.Name.Contains("PWN") ? "PWN" : null)
                        equals s.Code
                    where offerListIds.Contains(l.ListId)
                    select new BacklistEntry { Ean = i.Ean, SupplierId = s.SupplierId, DefaultQtyPerStore = 1 };
            return q.ToList();
        }

        public static IEnumerable<PromotionDemand> ToPromotionDemands(AutoOrdersContext db, int promoListId, int storeIdForDemo = 1)
        {
            var list = db.InputListItems.Where(i => i.ListId == promoListId).ToList();
            var supplier = db.Suppliers.FirstOrDefault(s => s.Type == SupplierType.PublisherBacklist); // demo: pierwszy wydawca
            foreach (var i in list)
            {
                yield return new PromotionDemand
                {
                    StoreId = storeIdForDemo,
                    Ean = i.Ean,
                    SupplierId = supplier?.SupplierId ?? 0,
                    Qty = (i.Priority ?? 0) > 0 ? i.Priority.Value : 5
                };
            }
        }
    }
}
