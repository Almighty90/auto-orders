namespace AutoOrders.Migrations
{
    using System;
    using System.Data.Entity.Migrations;
    
    public partial class Init : DbMigration
    {
        public override void Up()
        {
            CreateTable(
                "dbo.InputListItems",
                c => new
                    {
                        ItemId = c.Int(nullable: false, identity: true),
                        ListId = c.Int(nullable: false),
                        Ean = c.String(nullable: false, maxLength: 13),
                        Title = c.String(maxLength: 512),
                        Priority = c.Int(),
                        OfferPrice = c.Decimal(precision: 18, scale: 2),
                    })
                .PrimaryKey(t => t.ItemId)
                .ForeignKey("dbo.InputLists", t => t.ListId, cascadeDelete: true)
                .Index(t => t.ListId);
            
            CreateTable(
                "dbo.InputLists",
                c => new
                    {
                        ListId = c.Int(nullable: false, identity: true),
                        Type = c.Byte(nullable: false),
                        Name = c.String(nullable: false, maxLength: 256),
                        UploadedAt = c.DateTime(nullable: false),
                        UploadedByUserId = c.String(maxLength: 128),
                    })
                .PrimaryKey(t => t.ListId);
            
            CreateTable(
                "dbo.SupplierCatalog",
                c => new
                    {
                        Id = c.Int(nullable: false, identity: true),
                        SupplierId = c.Int(nullable: false),
                        Ean = c.String(nullable: false, maxLength: 13),
                        Title = c.String(maxLength: 512),
                        OfferPrice = c.Decimal(precision: 18, scale: 2),
                        IsActive = c.Boolean(nullable: false),
                    })
                .PrimaryKey(t => t.Id)
                .ForeignKey("dbo.Suppliers", t => t.SupplierId)
                .Index(t => t.SupplierId);
            
            CreateTable(
                "dbo.Suppliers",
                c => new
                    {
                        SupplierId = c.Int(nullable: false, identity: true),
                        Name = c.String(nullable: false, maxLength: 128),
                        Code = c.String(maxLength: 32),
                        Type = c.Byte(nullable: false),
                        MinOrderValue = c.Decimal(precision: 18, scale: 2),
                        MinOrderQty = c.Int(),
                        PackMultiple = c.Int(),
                        IsActive = c.Boolean(nullable: false),
                    })
                .PrimaryKey(t => t.SupplierId);
            
        }
        
        public override void Down()
        {
            DropForeignKey("dbo.SupplierCatalog", "SupplierId", "dbo.Suppliers");
            DropForeignKey("dbo.InputListItems", "ListId", "dbo.InputLists");
            DropIndex("dbo.SupplierCatalog", new[] { "SupplierId" });
            DropIndex("dbo.InputListItems", new[] { "ListId" });
            DropTable("dbo.Suppliers");
            DropTable("dbo.SupplierCatalog");
            DropTable("dbo.InputLists");
            DropTable("dbo.InputListItems");
        }
    }
}
