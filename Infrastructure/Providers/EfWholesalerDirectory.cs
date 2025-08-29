using System.Linq;
using AutoOrders.Domain;

namespace AutoOrders.Infrastructure.Providers
{
    public sealed class EfWholesalerDirectory : IWholesalerDirectory
    {
        private readonly AutoOrdersContext _db;
        public EfWholesalerDirectory(AutoOrdersContext db) { _db = db; }

        public int GetWholesalerAId()
            => _db.Suppliers.Where(s => s.Type == SupplierType.WholesalerA).Select(s => s.SupplierId).First();

        public int GetWholesalerBId()
            => _db.Suppliers.Where(s => s.Type == SupplierType.WholesalerB).Select(s => s.SupplierId).First();
    }
}
