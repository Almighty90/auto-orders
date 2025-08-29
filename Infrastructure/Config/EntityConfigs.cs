using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Entity.ModelConfiguration;
using AutoOrders.Infrastructure.Entities;

namespace AutoOrders.Infrastructure.Config
{
    internal class SupplierCfg : EntityTypeConfiguration<Supplier>
    {
        public SupplierCfg()
        {
            ToTable("Suppliers");
            HasKey(x => x.SupplierId);
            Property(x => x.SupplierId).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            Property(x => x.Name).IsRequired().HasMaxLength(128);
            Property(x => x.Code).HasMaxLength(32);
            Property(x => x.MinOrderValue).HasPrecision(18, 2);
            Property(x => x.IsActive).IsRequired();
            // Unikalny indeks na Code dodasz w migracji SQL-em (WHERE Code IS NOT NULL)
        }
    }

    internal class SupplierCatalogCfg : EntityTypeConfiguration<SupplierCatalog>
    {
        public SupplierCatalogCfg()
        {
            ToTable("SupplierCatalog");
            HasKey(x => x.Id);
            Property(x => x.Id).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            Property(x => x.Ean).IsRequired().HasMaxLength(13);
            Property(x => x.Title).HasMaxLength(512);
            Property(x => x.OfferPrice).HasPrecision(18, 2);

            HasRequired(x => x.Supplier)
                .WithMany()
                .HasForeignKey(x => x.SupplierId)
                .WillCascadeOnDelete(false);
        }
    }

    internal class InputListCfg : EntityTypeConfiguration<InputList>
    {
        public InputListCfg()
        {
            ToTable("InputLists");
            HasKey(x => x.ListId);
            Property(x => x.ListId).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            Property(x => x.Type).IsRequired();
            Property(x => x.Name).IsRequired().HasMaxLength(256);
            Property(x => x.UploadedAt).IsRequired();
            Property(x => x.UploadedByUserId).HasMaxLength(128);

            HasMany(x => x.Items).WithRequired(i => i.List).HasForeignKey(i => i.ListId);
        }
    }

    internal class InputListItemCfg : EntityTypeConfiguration<InputListItem>
    {
        public InputListItemCfg()
        {
            ToTable("InputListItems");
            HasKey(x => x.ItemId);
            Property(x => x.ItemId).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            Property(x => x.Ean).IsRequired().HasMaxLength(13);
            Property(x => x.Title).HasMaxLength(512);
            Property(x => x.OfferPrice).HasPrecision(18, 2);
        }
    }

    internal class GenerationRunCfg : EntityTypeConfiguration<GenerationRun>
    {
        public GenerationRunCfg()
        {
            ToTable("GenerationRuns");
            HasKey(x => x.RunId);
            Property(x => x.RunId).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            Property(x => x.Status).HasMaxLength(64);
            Property(x => x.Log).HasMaxLength(4000);
        }
    }

    internal class GeneratedOrderCfg : EntityTypeConfiguration<GeneratedOrder>
    {
        public GeneratedOrderCfg()
        {
            ToTable("GeneratedOrders");
            HasKey(x => x.GeneratedOrderId);
            Property(x => x.GeneratedOrderId).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            Property(x => x.CreatedAt).IsRequired();
            Property(x => x.Status).IsRequired();
            Property(x => x.Notes).HasMaxLength(1024);

            HasRequired(x => x.Run).WithMany(r => r.OutputOrders).HasForeignKey(x => x.RunId).WillCascadeOnDelete(false);
            HasRequired(x => x.Supplier).WithMany().HasForeignKey(x => x.SupplierId).WillCascadeOnDelete(false);

            HasMany(x => x.Lines).WithRequired(l => l.Order).HasForeignKey(l => l.GeneratedOrderId).WillCascadeOnDelete(true);
        }
    }

    internal class GeneratedOrderLineCfg : EntityTypeConfiguration<GeneratedOrderLine>
    {
        public GeneratedOrderLineCfg()
        {
            ToTable("GeneratedOrderLines");
            HasKey(x => x.LineId);
            Property(x => x.LineId).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            Property(x => x.Ean).IsRequired().HasMaxLength(13);
            Property(x => x.Title).HasMaxLength(512);
            Property(x => x.UnitPrice).HasPrecision(18, 2);
            Property(x => x.TotalQty).IsRequired();

            HasMany(x => x.Allocations).WithRequired(a => a.Line).HasForeignKey(a => a.LineId).WillCascadeOnDelete(true);
        }
    }

    internal class GeneratedOrderAllocationCfg : EntityTypeConfiguration<GeneratedOrderAllocation>
    {
        public GeneratedOrderAllocationCfg()
        {
            ToTable("GeneratedOrderAllocations");
            HasKey(x => x.AllocationId);
            Property(x => x.AllocationId).HasDatabaseGeneratedOption(DatabaseGeneratedOption.Identity);
            Property(x => x.BookstoreId).IsRequired();
            Property(x => x.Quantity).IsRequired();
            // UNIQUE(LineId, BookstoreId) dodaj w migracji SQL-em
        }
    }
}
