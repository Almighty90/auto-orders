using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json;

namespace AutoOrders.Infrastructure.Import
{
    public sealed class StoreDto
    {
        public string name { get; set; }
    }

    public sealed class StoresApiImporter : IDisposable
    {
        private readonly HttpClient _http;

        public StoresApiImporter()
        {
            _http = new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(60);
        }

        public List<StoreDto> Fetch(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                throw new ArgumentException("Stores URL is empty.", "url");

            var resp = _http.GetAsync(url).GetAwaiter().GetResult();
            resp.EnsureSuccessStatusCode();
            var json = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();

            var list = JsonConvert.DeserializeObject<List<StoreDto>>(json) ?? new List<StoreDto>();
            // Odfiltruj puste
            list.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.name));
            return list;
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }
}
