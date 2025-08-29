using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using AutoOrders.Domain;
using AutoOrders.Engine;
using AutoOrders.Infrastructure;
using AutoOrders.Infrastructure.Entities;
using AutoOrders.Infrastructure.Export;
using AutoOrders.Infrastructure.Import;
using AutoOrders.Infrastructure.Providers;
using AutoOrders.Infrastructure.Services;

namespace AutoOrders.ConsoleApp
{
    class Program
    {
        static void Main(string[] args)
        {
            using (var db = new AutoOrdersContext())
            {
                db.Database.Initialize(false);

                // 1) Pobierz dostawców z API i zsynchronizuj do DB
                var supUrl = ConfigurationManager.AppSettings["OrdersApi.SuppliersUrl"];
                var nameA = ConfigurationManager.AppSettings["WholesalerA.Name"] ?? "Hurtownia A";
                var nameB = ConfigurationManager.AppSettings["WholesalerB.Name"] ?? "Hurtownia B";

                try
                {
                    using (var sImporter = new SuppliersApiImporter())
                    {
                        var apiSuppliers = sImporter.Fetch(supUrl);
                        new SupplierSyncService(db).SyncFromApi(apiSuppliers, nameA, nameB);
                        Console.WriteLine($"Suppliers: zsynchronizowano {apiSuppliers.Count} z API.");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Suppliers API failed, fallback to existing DB: " + ex.Message);
                    // opcjonalnie: EnsureSuppliers(db); // tylko dla środowiska dev
                }

                // Nazwa księgarni: z args[0] lub z App.config
                string storeName = (args != null && args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]))
                                    ? args[0]
                                    : ConfigurationManager.AppSettings["Store.Name"] ?? "KASZUBSKA";

                // Mapowanie StoreId -> StoreName (jeśli masz wiele sklepów, zrób słownik; tu 1:1)
                int storeId = 1;

                // resolver: "Znak" -> SupplierId (po Code albo Name)
                Func<string, int?> resolveSupplierId = label =>
                {
                    if (string.IsNullOrWhiteSpace(label)) return null;
                    var lab = label.Trim();

                    // najpierw Code (dokładnie)
                    var id = db.Suppliers.Where(s => s.Code.Equals(lab, StringComparison.OrdinalIgnoreCase))
                                         .Select(s => (int?)s.SupplierId).FirstOrDefault();
                    if (id.HasValue) return id;

                    // potem Name (zawiera)
                    id = db.Suppliers.Where(s => s.Name.Contains(lab))
                                     .Select(s => (int?)s.SupplierId).FirstOrDefault();
                    return id;
                };

                Func<int, string> resolveStoreName = id => id == storeId ? storeName : storeName;

                // 1) STAŁE z API (URL z szablonu)
                var urlTpl = ConfigurationManager.AppSettings["OrdersApi.UrlTemplate"];
                List<StableDemand> stable;
                List<BacklistDemand> backlist;
                using (var importer = new AutoOrders.Infrastructure.Import.OrdersApiImporter())
                {
                    var res = importer.FetchMixedFromTemplate(urlTpl, storeName, storeId, resolveSupplierId);
                    stable = res.stable;
                    backlist = res.backlist;
                }

                Console.WriteLine($"API: Stable={stable.Count}, Backlist={backlist.Count}");


                var tracer = new ListTracer();
                Func<int, string> resolveWarehouseName = id =>
                {
                    var s = db.Suppliers.Find(id);
                    return s != null ? s.Name : null;
                };

                var engine = new AutoOrderEngine(
                    pa: new HurtServiceAvailabilityProvider(resolveWarehouseName),  // ⬅ tu
                    wh: new EfWholesalerDirectory(db),
                    titles: new EfTitleProvider(db),
                    log: tracer,
                    stock: new StoreServiceStockProvider(resolveStoreName),
                    supDir: new EfSupplierDirectory(db)
                );

                var promos = new List<PromotionDemand>();

                var orders = engine.Generate(promos, stable, backlist);

                var outDir = Path.Combine(Environment.CurrentDirectory, "out");
                var outPath = Path.Combine(outDir, $"AutoOrders_{DateTime.Now:yyyyMMdd_HHmm}.xlsx");

                // provider tytuł/wydawca (IndexDBApi)
                var metaProvider = new AutoOrders.Infrastructure.Providers.IndexDbTitlePublisherProvider();

                ExcelOrderExporterNpoi.Save(
                    orders,
                    outPath,
                    supplierName: id => db.Suppliers.Find(id)?.Code ?? id.ToString(),
                    storeName: id => $"Sklep {id}",
                    meta: metaProvider   // ← wstrzyknięte metadane
                );

                Console.WriteLine($"\nZapisano raport: {outPath}");


            }
        }
    }
}
