using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using AutoOrders.Domain;
using AutoOrders.Engine;
using AutoOrders.Infrastructure;
using AutoOrders.Infrastructure.Export;
using AutoOrders.Infrastructure.Import;
using AutoOrders.Infrastructure.Posting;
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

                // ===== 1) KONFIG / ENDPOINTY =====
                var suppliersUrl = ConfigurationManager.AppSettings["OrdersApi.SuppliersUrl"];     // np. http://localhost:58392/OrdersApi/suppliers
                var storesUrl = ConfigurationManager.AppSettings["OrdersApi.StoresUrl"];        // np. http://localhost:58392/OrdersApi/stores
                var ordersUrlTpl = ConfigurationManager.AppSettings["OrdersApi.UrlTemplate"];      // np. http://localhost:58392/OrdersApi/ForStore?name={store}
                var postApiUrl = ConfigurationManager.AppSettings["OrdersPostApi.Url"];          // np. http://localhost:58392/OrdersApi/Upload
                var wholesalerAName = ConfigurationManager.AppSettings["WholesalerA.Name"] ?? "Hurtownia A";
                var wholesalerBName = ConfigurationManager.AppSettings["WholesalerB.Name"] ?? "Hurtownia B";



                // ===== 2) DOSTAWCY Z API → ApiSupplierDirectory =====
                List<ApiSupplierDto> apiSuppliers = new List<ApiSupplierDto>();
                try
                {
                    using (var sImporter = new SuppliersApiImporter())
                    {
                        apiSuppliers = sImporter.Fetch(suppliersUrl) ?? new List<ApiSupplierDto>();
                        Console.WriteLine("Suppliers (API): " + apiSuppliers.Count);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Suppliers API error: " + ex.Message);
                    // Możesz zdecydować: return; lub pracować na pustym katalogu
                }

                var apiDir = new ApiSupplierDirectory(apiSuppliers, wholesalerAName, wholesalerBName);

                // resolver nazwy "magazynu"/hurtowni dla providera dostępności
                Func<int, string> resolveWarehouseName = id => apiDir.GetName(id);

                // ===== 3) LISTA SKLEPÓW Z API =====
                List<StoreDto> stores = new List<StoreDto>();
                try
                {
                    using (var stImporter = new StoresApiImporter())
                    {
                        stores = stImporter.Fetch(storesUrl) ?? new List<StoreDto>();
                        Console.WriteLine("Stores (API): " + stores.Count);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Stores API error: " + ex.Message);
                    // Możesz awaryjnie dodać jeden sklep:
                    // stores.Add(new StoreDto { name = "KASZUBSKA" });
                }

                if (stores.Count == 0)
                {
                    Console.WriteLine("Brak sklepów do przetworzenia.");
                    return;
                }

                // ===== 4) PĘTLA PO SKLEPACH =====
                var metaProvider = new IndexDbTitlePublisherProvider(); // do Excela
                var outDir = Path.Combine(Environment.CurrentDirectory, "out");
                Directory.CreateDirectory(outDir);

                // Funkcje do POST/Excel (nazwy/typy z API)
                Func<int, string> supplierName = id => apiDir.GetName(id) ?? id.ToString();
                Func<int, SupplierType> supplierType = id => apiDir.GetType(id);

                int storeCounter = 0;
                foreach (var store in stores)
                {
                    storeCounter++;
                    var storeName = (store != null ? store.name : null);
                    if (string.IsNullOrWhiteSpace(storeName))
                        continue;

                    // przypisz lokalny StoreId (jeśli nie masz swoich ID)
                    int storeId = storeCounter;

                    // resolver StoreId -> StoreName (dla stock providera, buildera POST i Excela)
                    Func<int, string> resolveStoreName = id => storeId == id ? storeName : storeName;

                    Console.WriteLine();
                    Console.WriteLine("=== SKLEP: " + storeName + " ===");

                    // 4.1) pobierz zamówienia (Stable + Backlist) dla sklepu
                    List<StableDemand> stable;
                    List<BacklistDemand> backlist;

                    using (var importer = new OrdersApiImporter())
                    {
                        var res = importer.FetchMixedFromTemplate(
                            ordersUrlTpl,
                            storeName,
                            storeId,
                            // label -> SupplierId (po nazwie z API)
                            delegate (string label)
                            {
                                if (string.IsNullOrWhiteSpace(label)) return null;
                                var id = apiDir.TryGetIdByName(label.Trim());
                                return id;
                            });

                        stable = (res.stable ?? new List<StableDemand>());
                        backlist = (res.backlist ?? new List<BacklistDemand>());
                    }

                    Console.WriteLine("Orders API: Stable=" + stable.Count + ", Backlist=" + backlist.Count);

                    // 4.2) silnik (per sklep, żeby stock provider miał właściwy resolver)
                    var tracer = new ListTracer();
                    var engine = new AutoOrderEngine(
                        pa: new HurtServiceAvailabilityProvider(resolveWarehouseName),
                        wh: apiDir,
                        titles: new EfTitleProvider(db),
                        log: tracer,
                        stock: new StoreServiceStockProvider(resolveStoreName),
                        supDir: apiDir
                    );

                    var promos = new List<PromotionDemand>(); // brak promocji z API — pusta lista
                    var orders = engine.Generate(promos, stable, backlist);

                    // 4.3) POST do API (per sklep)
                    var builder = new PostOrderBuilder(supplierName, resolveStoreName, supplierType);
                    var postOrders = builder.Build(orders, DateTime.UtcNow);

                    if (!string.IsNullOrWhiteSpace(postApiUrl))
                    {
                        try
                        {
                            using (var poster = new ApiOrderPoster(postApiUrl))
                            {
                                var response = poster.PostAsync(postOrders).GetAwaiter().GetResult();
                                Console.WriteLine("POST[" + storeName + "] -> " + (response.Ok ? "OK" : "FAIL") + " (" + response.StatusCode + ")");
                                if (!response.Ok) Console.WriteLine(response.ResponseBody);
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("POST error [" + storeName + "]: " + ex.Message);
                        }
                    }
                    else
                    {
                        Console.WriteLine("Brak AppSettings[\"OrdersPostApi.Url\"]. Pomijam POST dla " + storeName + ".");
                    }

                    // 4.4) Excel per sklep
                    var safeStore = Slugify(storeName);
                    var outPath = Path.Combine(outDir, "AutoOrders_" + safeStore + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".xlsx");

                    ExcelOrderExporterNpoi.Save(
                        orders,
                        outPath,
                        supplierName: id => apiDir.GetName(id) ?? id.ToString(),
                        storeName: id => resolveStoreName(id),
                        meta: metaProvider
                    );

                    Console.WriteLine("Raport Excel zapisany: " + outPath);

                    // 4.5) Log (opcjonalnie)
                    foreach (var line in tracer.Entries) Console.WriteLine(line);
                }

                Console.WriteLine();
                Console.WriteLine("Przetworzono sklepów: " + storeCounter);
            }
        }

        private static string Slugify(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "STORE";
            var chars = input.Trim().ToUpperInvariant().ToCharArray();
            var arr = new List<char>(chars.Length);
            for (int i = 0; i < chars.Length; i++)
            {
                var ch = chars[i];
                if (char.IsLetterOrDigit(ch)) arr.Add(ch);
                else if (arr.Count == 0 || arr[arr.Count - 1] != '-') arr.Add('-');
            }
            var s = new string(arr.ToArray()).Trim('-');
            return string.IsNullOrEmpty(s) ? "STORE" : s;
        }
    }
}
