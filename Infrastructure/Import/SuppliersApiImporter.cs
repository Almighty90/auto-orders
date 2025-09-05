using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using AutoOrders.Infrastructure.Services;
using Newtonsoft.Json;

namespace AutoOrders.Infrastructure.Import
{
    public sealed class SuppliersApiImporter : IDisposable
    {
        private readonly HttpClient _http;
        private readonly bool _dispose;

        public SuppliersApiImporter(HttpClient http = null)
        {
            if (http == null)
            {
                _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                _dispose = true;
            }
            else { _http = http; _dispose = false; }
        }

        public List<ApiSupplierDto> Fetch(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentNullException(nameof(url));
            var json = GetStringWithRetry(url, 3, 250);
            var list = JsonConvert.DeserializeObject<List<ApiSupplierDto>>(json) ?? new List<ApiSupplierDto>();
            return list;
        }

        private string GetStringWithRetry(string url, int attempts, int delayMs)
        {
            Exception last = null; var delay = delayMs;
            for (int i = 0; i < attempts; i++)
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        var resp = _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead)
                                        .GetAwaiter().GetResult();
                        resp.EnsureSuccessStatusCode();
                        return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    }
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (i < attempts - 1) { Thread.Sleep(delay); delay *= 2; }
                }
            }
            throw new InvalidOperationException($"Suppliers API failed: {url}", last);
        }

        public void Dispose() { if (_dispose) _http?.Dispose(); }

        public sealed class ApiSupplier
        {
            public string name { get; set; }
            public decimal? minOrderValue { get; set; }
            public string extra1 { get; set; }
            public string extra2 { get; set; }
            public string extra3 { get; set; }
        }
    }
}
