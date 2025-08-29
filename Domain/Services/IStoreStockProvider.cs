// AutoOrders.Domain/Services/IStoreStockProvider.cs
using System.Collections.Generic;

namespace AutoOrders.Domain
{
    public interface IStoreStockProvider
    {
        // Pojedynczy odczyt (opcjonalnie)
        int Get(int storeId, string ean);

        // Preferowany wariant batch – jeden sklep, wiele EAN-ów
        Dictionary<string, int> GetMany(int storeId, IEnumerable<string> eans);
    }
}
