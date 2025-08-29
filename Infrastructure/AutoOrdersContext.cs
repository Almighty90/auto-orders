using System.Data.Entity;
using AutoOrders.Infrastructure.Entities;
using AutoOrders.Infrastructure.Config;

namespace AutoOrders.Infrastructure
{
    public class AutoOrdersContext : DbContext
    {
        public AutoOrdersContext() : base("AutoOrdersDb") { }

        public DbSet<Supplier> Suppliers { get; set; }
        public DbSet<SupplierCatalog> SupplierCatalog { get; set; }
        public DbSet<InputList> InputLists { get; set; }
        public DbSet<InputListItem> InputListItems { get; set; }

        // (na później) jeśli chcesz zapisywać „runy”:
        public DbSet<GenerationRun> GenerationRuns { get; set; }
        public DbSet<GeneratedOrder> GeneratedOrders { get; set; }
        public DbSet<GeneratedOrderLine> GeneratedOrderLines { get; set; }
        public DbSet<GeneratedOrderAllocation> GeneratedOrderAllocations { get; set; }

        protected override void OnModelCreating(DbModelBuilder mb)
        {
            mb.Configurations.Add(new SupplierCfg());
            mb.Configurations.Add(new SupplierCatalogCfg());
            mb.Configurations.Add(new InputListCfg());
            mb.Configurations.Add(new InputListItemCfg());

            mb.Configurations.Add(new GenerationRunCfg());
            mb.Configurations.Add(new GeneratedOrderCfg());
            mb.Configurations.Add(new GeneratedOrderLineCfg());
            mb.Configurations.Add(new GeneratedOrderAllocationCfg());

            base.OnModelCreating(mb);
        }
    }
}
