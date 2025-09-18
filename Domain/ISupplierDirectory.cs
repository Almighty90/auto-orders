// AutoOrders.Domain/ISupplierDirectory.cs
namespace AutoOrders.Domain
{
    public interface ISupplierDirectory
    {
        decimal GetMinOrderValue(int supplierId); // 0 jeśli brak minimum

        string GetName(int supplierId);          // null jeśli brak
    }
}
