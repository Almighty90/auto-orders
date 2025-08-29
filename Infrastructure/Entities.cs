using System;
using System.Collections.Generic;
using AutoOrders.Domain;

namespace AutoOrders.Infrastructure.Entities
{
    public class Supplier
    {
        public int SupplierId { get; set; }
        public string Name { get; set; }
        public string Code { get; set; }   // np. "HURTA","HURTB","MUZA"
        public SupplierType Type { get; set; }
        public decimal? MinOrderValue { get; set; }
        public int? MinOrderQty { get; set; }
        public int? PackMultiple { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public class SupplierCatalog
    {
        public int Id { get; set; }
        public int SupplierId { get; set; }
        public string Ean { get; set; }
        public string Title { get; set; }
        public decimal? OfferPrice { get; set; }
        public bool IsActive { get; set; } = true;

        public virtual Supplier Supplier { get; set; }
    }

    public enum InputListType : byte { Nowosci = 0, Topka = 1, OfertaWydawcy = 2, Promocja = 3 }

    public class InputList
    {
        public int ListId { get; set; }
        public InputListType Type { get; set; }
        public string Name { get; set; }
        public DateTime UploadedAt { get; set; }
        public string UploadedByUserId { get; set; }
        public virtual ICollection<InputListItem> Items { get; set; }
    }

    public class InputListItem
    {
        public int ItemId { get; set; }
        public int ListId { get; set; }
        public string Ean { get; set; }
        public string Title { get; set; }
        public int? Priority { get; set; }
        public decimal? OfferPrice { get; set; }
        public virtual InputList List { get; set; }
    }

    // (opcjonalnie) zapis runów do DB – można dodać później
    public class GenerationRun
    {
        public int RunId { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
        public string Status { get; set; }
        public string Log { get; set; }
        public virtual ICollection<GeneratedOrder> OutputOrders { get; set; }
    }

    public enum GenerationOrderStatus : byte { Draft = 0, Reviewed = 1, Released = 2, Cancelled = 3 }

    public class GeneratedOrder
    {
        public int GeneratedOrderId { get; set; }
        public int RunId { get; set; }
        public int SupplierId { get; set; }
        public DateTime CreatedAt { get; set; }
        public GenerationOrderStatus Status { get; set; }
        public string Notes { get; set; }
        public virtual GenerationRun Run { get; set; }
        public virtual Supplier Supplier { get; set; }
        public virtual ICollection<GeneratedOrderLine> Lines { get; set; }
    }

    public class GeneratedOrderLine
    {
        public int LineId { get; set; }
        public int GeneratedOrderId { get; set; }
        public string Ean { get; set; }
        public string Title { get; set; }
        public decimal? UnitPrice { get; set; }
        public int TotalQty { get; set; }
        public virtual GeneratedOrder Order { get; set; }
        public virtual ICollection<GeneratedOrderAllocation> Allocations { get; set; }
    }

    public class GeneratedOrderAllocation
    {
        public int AllocationId { get; set; }
        public int LineId { get; set; }
        public int BookstoreId { get; set; }
        public int Quantity { get; set; }
        public virtual GeneratedOrderLine Line { get; set; }
    }
}
