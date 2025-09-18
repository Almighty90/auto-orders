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
            //using (var db = new AutoOrdersContext())
            {
                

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
                    // ewentualnie: return;
                }

                var apiDir = new ApiSupplierDirectory(apiSuppliers, wholesalerAName, wholesalerBName);

                // ID specjalnego dostawcy "Zapowiedzi" (jeśli istnieje w API)
                var announcementsSupplierId = apiDir.TryGetIdByName("Zapowiedzi");

                // ===== ALIASY DOSTAWCÓW (raz) =====
                var aliasesCsv = ConfigurationManager.AppSettings["Orders.SupplierAliases"]; // np. "Dressler=Dressler Dublin|Znak=Wydawnictwo Znak"
                var aliases = ApiSupplierDirectory.ParseAliases(aliasesCsv);

                // ===== FILTRY URUCHOMIENIA =====
                var runOnlySuppliersCsv = ConfigurationManager.AppSettings["Orders.RunOnlySuppliers"];
                var runOnlyTypeStr = ConfigurationManager.AppSettings["Orders.RunOnlySupplierType"];
                var includeStableStr = ConfigurationManager.AppSettings["Orders.IncludeStable"];

                bool includeStable = !string.Equals(includeStableStr, "false", StringComparison.OrdinalIgnoreCase);

                // (opcjonalnie) nadpisanie filtrów z CLI:
                foreach (var a in args ?? new string[0])
                {
                    if (a.StartsWith("--suppliers=", StringComparison.OrdinalIgnoreCase))
                        runOnlySuppliersCsv = a.Substring("--suppliers=".Length);
                    else if (a.StartsWith("--type=", StringComparison.OrdinalIgnoreCase))
                        runOnlyTypeStr = a.Substring("--type=".Length);
                    else if (string.Equals(a, "--no-stable", StringComparison.OrdinalIgnoreCase))
                        includeStable = false;
                }

                // Zbuduj zestaw SupplierId z nazw CSV (z aliasami i miękkim dopasowaniem)
                var runOnlySupplierIds = new HashSet<int>();
                if (!string.IsNullOrWhiteSpace(runOnlySuppliersCsv))
                {
                    var names = runOnlySuppliersCsv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var nm in names)
                    {
                        var id = apiDir.TryResolveIdByLabel(nm.Trim(), aliases);
                        if (id.HasValue) runOnlySupplierIds.Add(id.Value);
                    }
                }

                // Parsuj typ dostawcy
                SupplierType? runOnlyType = null;
                if (!string.IsNullOrWhiteSpace(runOnlyTypeStr))
                {
                    SupplierType parsed;
                    if (Enum.TryParse(runOnlyTypeStr.Trim(), true, out parsed))
                        runOnlyType = parsed;
                }

                // echo filtrów
                Console.WriteLine("Filters: includeStable=" + includeStable
                    + ", runOnlySuppliers=" + (string.IsNullOrWhiteSpace(runOnlySuppliersCsv) ? "(all)" : runOnlySuppliersCsv)
                    + ", runOnlyType=" + (runOnlyType.HasValue ? runOnlyType.Value.ToString() : "(all)"));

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

#if DEBUG
                    // w debugu możesz tu wymusić konkretny sklep, np.:
                    if (!string.Equals(store.name, "ABECADŁO", StringComparison.OrdinalIgnoreCase)) continue;
#endif
                    storeCounter++;
                    var storeName = (store != null ? store.name : null);
                    if (string.IsNullOrWhiteSpace(storeName))
                        continue;

                    // przypisz lokalny StoreId (jeśli nie masz swoich ID)
                    int storeId = storeCounter;

                    // resolver StoreId -> StoreName (dla stock providera, buildera POST i Excela)
                    Func<int, string> resolveStoreName = id => storeName;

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
                            // label -> SupplierId (miękkie dopasowanie + aliasy)
                            label =>
                            {
                                if (string.IsNullOrWhiteSpace(label)) return null;
                                var id = apiDir.TryResolveIdByLabel(label.Trim(), aliases);
                                if (!id.HasValue)
                                    Console.WriteLine("[WARN] Nie zmapowano dostawcy dla etykiety: '" + label + "'");
                                return id;
                            });

                        stable = (res.stable ?? new List<StableDemand>());
                        backlist = (res.backlist ?? new List<BacklistDemand>());
                    }

                    // ====== APLIKUJ FILTRY ======

                    // wyłączenie stałych (Nowości/Topka)
                    if (!includeStable)
                        stable = new List<StableDemand>();

                    // filtr tylko wskazani dostawcy (po ID)
                    if (runOnlySupplierIds.Count > 0)
                        backlist = backlist.FindAll(b => runOnlySupplierIds.Contains(b.SupplierId));

                    // filtr po typie dostawcy (np. tylko PublisherBacklist)
                    if (runOnlyType.HasValue)
                        backlist = backlist.FindAll(b => apiDir.GetType(b.SupplierId) == runOnlyType.Value);

                    Console.WriteLine("Orders API: Stable=" + stable.Count + ", Backlist=" + backlist.Count);

                    // 4.2) silnik (per sklep)
                    var tracer = new ListTracer();
                    var engine = new AutoOrderEngine(
                        pa: new HurtServiceAvailabilityProvider(resolveWarehouseName),
                        wh: apiDir,
                        titles: new EanTitleProvider(),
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

                    // 4.5) Log (opcjonalnie – na końcu sklepu)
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
