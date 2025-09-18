using System.Linq;
using AutoOrders.Domain;

namespace AutoOrders.Infrastructure.Providers
{
    public sealed class EfTitleProvider : ITitleProvider
    {
        private readonly AutoOrdersContext _db;
        public EfTitleProvider(AutoOrdersContext db) { _db = db; }

        public string GetTitle(string ean)
            => _db.SupplierCatalog.Where(c => c.Ean == ean && c.Title != null)
                                  .Select(c => c.Title).FirstOrDefault()
               ?? ean;
    }

    public sealed class EanTitleProvider : ITitleProvider
    {
        public string GetTitle(string ean)
            => ean;
    }
}
