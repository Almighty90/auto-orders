namespace AutoOrders.Migrations
{
    using System;
    using System.Data.Entity.Migrations;
    
    public partial class AddGeneration : DbMigration
    {
        public override void Up()
        {
            CreateTable(
                "dbo.GenerationRuns",
                c => new
                {
                    RunId = c.Int(nullable: false, identity: true),
                    StartedAt = c.DateTime(nullable: false),
                    FinishedAt = c.DateTime(),
                    Status = c.String(maxLength: 64),
                    Log = c.String(maxLength: 4000),
                })
                .PrimaryKey(t => t.RunId);

            CreateTable(
                "dbo.GeneratedOrders",
                c => new
                {
                    GeneratedOrderId = c.Int(nullable: false, identity: true),
                    RunId = c.Int(nullable: false),
                    SupplierId = c.Int(nullable: false),
                    CreatedAt = c.DateTime(nullable: false),
                    Status = c.Byte(nullable: false),
                    Notes = c.String(maxLength: 1024),
                })
                .PrimaryKey(t => t.GeneratedOrderId)
                .ForeignKey("dbo.GenerationRuns", t => t.RunId)
                .ForeignKey("dbo.Suppliers", t => t.SupplierId)
                .Index(t => t.RunId)
                .Index(t => t.SupplierId);

            CreateTable(
                "dbo.GeneratedOrderLines",
                c => new
                {
                    LineId = c.Int(nullable: false, identity: true),
                    GeneratedOrderId = c.Int(nullable: false),
                    Ean = c.String(nullable: false, maxLength: 13),
                    Title = c.String(maxLength: 512),
                    UnitPrice = c.Decimal(precision: 18, scale: 2),
                    TotalQty = c.Int(nullable: false),
                })
                .PrimaryKey(t => t.LineId)
                .ForeignKey("dbo.GeneratedOrders", t => t.GeneratedOrderId, cascadeDelete: true)
                .Index(t => t.GeneratedOrderId)
                .Index(t => t.Ean);

            CreateTable(
                "dbo.GeneratedOrderAllocations",
                c => new
                {
                    AllocationId = c.Int(nullable: false, identity: true),
                    LineId = c.Int(nullable: false),
                    BookstoreId = c.Int(nullable: false),
                    Quantity = c.Int(nullable: false),
                })
                .PrimaryKey(t => t.AllocationId)
                .ForeignKey("dbo.GeneratedOrderLines", t => t.LineId, cascadeDelete: true)
                .Index(t => t.LineId);

            // Indeksy dodatkowe / unikalności
            Sql("CREATE UNIQUE INDEX IX_GeneratedOrderAllocations_Line_Store ON dbo.GeneratedOrderAllocations(LineId, BookstoreId);");
            Sql("CREATE INDEX IX_GeneratedOrderLines_Ean ON dbo.GeneratedOrderLines(Ean);");
            // (opcjonalnie) szybkie filtry po Status/CreatedAt/SupplierId:
            Sql("CREATE INDEX IX_GeneratedOrders_Status ON dbo.GeneratedOrders(Status);");
            Sql("CREATE INDEX IX_GeneratedOrders_CreatedAt ON dbo.GeneratedOrders(CreatedAt);");
        }

        public override void Down()
        {
            DropIndex("dbo.GeneratedOrders", new[] { "CreatedAt" });
            DropIndex("dbo.GeneratedOrders", new[] { "Status" });
            DropForeignKey("dbo.GeneratedOrderAllocations", "LineId", "dbo.GeneratedOrderLines");
            DropForeignKey("dbo.GeneratedOrderLines", "GeneratedOrderId", "dbo.GeneratedOrders");
            DropForeignKey("dbo.GeneratedOrders", "SupplierId", "dbo.Suppliers");
            DropForeignKey("dbo.GeneratedOrders", "RunId", "dbo.GenerationRuns");
            DropIndex("dbo.GeneratedOrderAllocations", new[] { "LineId" });
            DropIndex("dbo.GeneratedOrderLines", new[] { "Ean" });
            DropIndex("dbo.GeneratedOrderLines", new[] { "GeneratedOrderId" });
            DropIndex("dbo.GeneratedOrders", new[] { "SupplierId" });
            DropIndex("dbo.GeneratedOrders", new[] { "RunId" });
            DropTable("dbo.GeneratedOrderAllocations");
            DropTable("dbo.GeneratedOrderLines");
            DropTable("dbo.GeneratedOrders");
            DropTable("dbo.GenerationRuns");
        }

    }
}
