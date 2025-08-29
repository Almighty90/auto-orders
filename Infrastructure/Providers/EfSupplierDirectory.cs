// AutoOrders.Infrastructure/Providers/EfSupplierDirectory.cs
using System.Linq;
using AutoOrders.Domain;
using AutoOrders.Infrastructure.Entities;

namespace AutoOrders.Infrastructure.Providers
{
    public sealed class EfSupplierDirectory : ISupplierDirectory
    {
        private readonly AutoOrdersContext _db;
        public EfSupplierDirectory(AutoOrdersContext db) { _db = db; }
        public decimal GetMinOrderValue(int supplierId)
            => _db.Suppliers.Where(s => s.SupplierId == supplierId)
                            .Select(s => (decimal?)s.MinOrderValue).FirstOrDefault() ?? 0m;
    }
}
