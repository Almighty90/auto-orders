using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace AutoOrders.Infrastructure.Posting
{
    public sealed class ApiOrderPoster : IDisposable
    {
        private readonly HttpClient _http;
        private readonly string _endpointUrl;

        public ApiOrderPoster(string endpointUrl, TimeSpan? timeout = null)
        {
            _endpointUrl = endpointUrl ?? throw new ArgumentNullException(nameof(endpointUrl));
            _http = new HttpClient();
            _http.Timeout = timeout ?? TimeSpan.FromSeconds(60);
        }

        public async Task<PostResult> PostAsync(IEnumerable<PostOrderDto> orders)
        {
            var payload = JsonConvert.SerializeObject(orders, new JsonSerializerSettings
            {
                NullValueHandling = NullValueHandling.Ignore
            });

            using (var req = new HttpRequestMessage(HttpMethod.Post, _endpointUrl))
            {
                req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                var resp = await _http.SendAsync(req).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                return new PostResult
                {
                    Ok = resp.IsSuccessStatusCode,
                    StatusCode = (int)resp.StatusCode,
                    ResponseBody = body
                };
            }
        }

        public void Dispose() => _http.Dispose();
    }

    public sealed class PostResult
    {
        public bool Ok { get; set; }
        public int StatusCode { get; set; }
        public string ResponseBody { get; set; }
    }
}
