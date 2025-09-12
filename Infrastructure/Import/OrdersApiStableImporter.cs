using AutoOrders.Domain;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;

namespace AutoOrders.Infrastructure.Import
{
    public sealed class OrdersApiImporter : IDisposable
    {
        private readonly HttpClient _http;
        private readonly bool _disposeHttp;

        public OrdersApiImporter(HttpClient http = null)
        {
            if (http == null)
            {
                _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                _disposeHttp = true;
            }
            else { _http = http; _disposeHttp = false; }
        }

        public (List<StableDemand> stable, List<BacklistDemand> backlist) FetchMixedFromTemplate(
            string urlTemplate,
            string storeName,
            int storeId,
            Func<string, int?> resolveSupplierId) // label -> SupplierId
        {
            if (string.IsNullOrWhiteSpace(urlTemplate)) throw new ArgumentNullException(nameof(urlTemplate));
            if (string.IsNullOrWhiteSpace(storeName)) throw new ArgumentNullException(nameof(storeName));
            if (resolveSupplierId == null) throw new ArgumentNullException(nameof(resolveSupplierId));

            var url = urlTemplate.Replace("{store}", Uri.EscapeDataString(storeName));
            var json = GetStringWithRetry(url, attempts: 3, initialDelayMs: 300);

            var items = JsonConvert.DeserializeObject<ApiItemResponse>(json).items ?? new List<ApiItem>();

            var stable = new List<StableDemand>(capacity: items.Count);
            var backlist = new List<BacklistDemand>();

            foreach (var it in items)
            {
                if (string.IsNullOrWhiteSpace(it.ean) || it.qty <= 0) continue;
                var ean = it.ean.Trim();
                if (ean.Length != 13 || !ean.All(char.IsDigit)) continue;

                var type = (it.type ?? "").Trim();

                if (IsNowosc(type))
                {
                    stable.Add(new StableDemand
                    {
                        StoreId = storeId,
                        Ean = ean,
                        Qty = it.qty,
                        Source = StableSource.Nowosci,
                        IsOverlapWithBacklist = false,
                        BacklistSupplierId = null
                    });
                }
                else if (IsTopka(type))
                {
                    stable.Add(new StableDemand
                    {
                        StoreId = storeId,
                        Ean = ean,
                        Qty = it.qty,
                        Source = StableSource.Topka,
                        IsOverlapWithBacklist = false,
                        BacklistSupplierId = null
                    });
                }
                else
                {
                    var label = LabelFromType(type);
                    var supplierId = resolveSupplierId(label) ?? 0;
                    if (supplierId == 0) continue;

                    backlist.Add(new BacklistDemand
                    {
                        StoreId = storeId,
                        Ean = ean,
                        SupplierId = supplierId,
                        Qty = it.qty,
                        ApiUnitPrice = it.price // ← pobrana cena z API (może być null)
                    });
                }

            }

            // Ustaw overlapy: jeśli EAN występuje w backliście → oznacz stable i zapisz wydawcę
            var backlistByEan = backlist.GroupBy(b => b.Ean).ToDictionary(g => g.Key, g => g.First().SupplierId, StringComparer.Ordinal);
            foreach (var sd in stable)
            {
                if (backlistByEan.TryGetValue(sd.Ean, out var pub))
                {
                    sd.IsOverlapWithBacklist = true;
                    sd.BacklistSupplierId = pub;
                }
            }

            return (stable, backlist);
        }

        private static bool IsNowosc(string t) => (t ?? "").Trim().StartsWith("Nowo", StringComparison.OrdinalIgnoreCase);
        private static bool IsTopka(string t) => (t ?? "").Trim().StartsWith("Top", StringComparison.OrdinalIgnoreCase);

        private static string LabelFromType(string t)
        {
            if (string.IsNullOrWhiteSpace(t)) return "";
            var cut = t.IndexOf(" - ", StringComparison.Ordinal);
            return (cut >= 0 ? t.Substring(0, cut) : t).Trim();
        }

        private string GetStringWithRetry(string url, int attempts, int initialDelayMs)
        {
            Exception last = null; int delay = initialDelayMs;
            for (int i = 1; i <= attempts; i++)
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        var resp = _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                        resp.EnsureSuccessStatusCode();
                        return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    }
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (i < attempts) { Thread.Sleep(delay); delay *= 2; continue; }
                }
            }
            throw new InvalidOperationException($"Nie udało się pobrać danych z API: {url}", last);
        }

        private sealed class ApiItemResponse
        {
            public bool ok { get; set; }
            public List<ApiItem> items { get; set; }
        }

        private sealed class ApiItem
        {
            public string ean { get; set; }
            public int qty { get; set; }
            public string type { get; set; }
            public decimal? price { get; set; }   // ← NOWE
        }


        public void Dispose() { if (_disposeHttp) _http?.Dispose(); }
    }
}
