using System.Collections.Generic;
using System.Linq;

namespace AutoOrders.Domain
{
    public enum SupplierType : byte { PublisherBacklist = 0, WholesalerA = 1, WholesalerB = 2 }
    public enum StableSource : byte { Nowosci = 0, Topka = 1 }

    // —— DTO wejściowe ——
    public sealed class PromotionDemand
    {
        public int StoreId { get; set; }
        public string Ean { get; set; }
        public int SupplierId { get; set; } // narzucony dostawca (promocja)
        public int Qty { get; set; }
    }

    public sealed class StableDemand
    {
        public int StoreId { get; set; }
        public string Ean { get; set; }
        public int Qty { get; set; }
        public StableSource Source { get; set; }
        public bool IsOverlapWithBacklist { get; set; }
        public int? BacklistSupplierId { get; set; }
    }

    public sealed class BacklistEntry
    {
        public string Ean { get; set; }
        public int SupplierId { get; set; } // wydawca
        public int DefaultQtyPerStore { get; set; } = 1; // opcjonalne użycie
    }

    // —— DTO pomocnicze/prowiderów ——
    public sealed class PriceAvailability
    {
        public bool IsAvailable { get; set; }
        public decimal Price { get; set; }
        public decimal MarginPct { get; set; } // nieużywane w „prostej” wersji
    }

    // —— DTO wyjściowe (wynik silnika) ——
    public sealed class SupplierOrderLine
    {
        public string Ean { get; set; }
        public string Title { get; set; }
        public decimal UnitPrice { get; set; }
        public Dictionary<int, int> QtyPerStore { get; set; } = new Dictionary<int, int>();
    }

    public sealed class SupplierOrder
    {
        public int SupplierId { get; set; }
        public List<SupplierOrderLine> Lines { get; set; } = new List<SupplierOrderLine>();

    }

    // —— Interfejsy używane przez silnik ——
    public interface IPriceAvailabilityProvider
    {
        PriceAvailability Get(int supplierId, string ean);

        // NEW: batch
        Dictionary<string, PriceAvailability> GetMany(int supplierId, IEnumerable<string> eans);
    }


    public interface IWholesalerDirectory
    {
        int GetWholesalerAId();
        int GetWholesalerBId();

        string  GetName(int supplierId);          // null jeśli brak
    }

    public interface ITitleProvider
    {
        string GetTitle(string ean);
    }

    public interface ITracer
    {
        void Info(string msg);
        void Warn(string msg);
    }

    public sealed class AvailabilityDto
    {
        public string SupplierCode { get; set; } // np. "HURTA"
        public string Ean { get; set; }          // "978..."
        public bool Available { get; set; }
        public decimal? Price { get; set; }      // opcjonalnie
        public decimal? MarginPct { get; set; }  // opcjonalnie
    }

    // AutoOrders.Domain/Models/BacklistDemand.cs
    public sealed class BacklistDemand
    {
        public int StoreId { get; set; }
        public string Ean { get; set; }
        public int SupplierId { get; set; }
        public int Qty { get; set; }

        // NOWE: cena jednostkowa z API (dla wydawcy); null jeśli brak w payloadzie
        public decimal? ApiUnitPrice { get; set; }
    }


    // (na przyszłość) do batchowego endpointu
    public sealed class AvailabilityBatchResponse
    {
        public System.Collections.Generic.List<AvailabilityDto> Items { get; set; }
    }
}
