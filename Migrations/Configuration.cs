namespace AutoOrders.Migrations
{
    using AutoOrders.Domain;
    using AutoOrders.Infrastructure;
    using AutoOrders.Infrastructure.Entities;
    using System;
    using System.Data.Entity;
    using System.Data.Entity.Migrations;
    using System.Linq;

    internal sealed class Configuration : DbMigrationsConfiguration<AutoOrders.Infrastructure.AutoOrdersContext>
    {
        public Configuration()
        {
            AutomaticMigrationsEnabled = false;
        }

        protected override void Seed(AutoOrders.Infrastructure.AutoOrdersContext ctx)
        {

            if (!ctx.Suppliers.Any())
            {
                ctx.Suppliers.AddRange(new[] {
                    new Supplier { Name="Hurtownia A", Code="HURTA", Type=SupplierType.WholesalerA, MinOrderValue=300m },
                    new Supplier { Name="Hurtownia B", Code="HURTB", Type=SupplierType.WholesalerB, MinOrderValue=250m },
                    new Supplier { Name="Wydawca MUZA", Code="MUZA", Type=SupplierType.PublisherBacklist, MinOrderValue=500m },
                    new Supplier { Name="Wydawca Znak", Code="ZNAK", Type=SupplierType.PublisherBacklist, MinOrderValue=500m },
                    new Supplier { Name="Wydawca PWN", Code="PWN", Type=SupplierType.PublisherBacklist, MinOrderValue=500m },
                });
                ctx.SaveChanges();
            }

            if (!ctx.GenerationRuns.Any())
            {
                var run = ctx.GenerationRuns.Add(new GenerationRun
                {
                    StartedAt = DateTime.Now,
                    FinishedAt = DateTime.Now,
                    Status = "Success",
                    Log = "Init seed"
                });
                ctx.SaveChanges();

                var supplier = ctx.Suppliers.First(); // przykładowy
                var order = ctx.GeneratedOrders.Add(new GeneratedOrder
                {
                    RunId = run.RunId,
                    SupplierId = supplier.SupplierId,
                    CreatedAt = DateTime.Now,
                    Status = GenerationOrderStatus.Draft,
                    Notes = "Seed"
                });
                ctx.SaveChanges();

                ctx.GeneratedOrderLines.Add(new GeneratedOrderLine
                {
                    GeneratedOrderId = order.GeneratedOrderId,
                    Ean = "9788328700001",
                    Title = "Seed title",
                    UnitPrice = 29.99m,
                    TotalQty = 5
                });
                ctx.SaveChanges();
            }
        }
    }
}

