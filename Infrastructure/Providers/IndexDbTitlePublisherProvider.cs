using System;
using System.Collections.Generic;
using System.Linq;
using IndexDBApi;

namespace AutoOrders.Infrastructure.Providers
{
    public interface ITitlePublisherProvider
    {
        // Zwraca: EAN -> (Title, Publisher)
        Dictionary<string, (string Title, string Publisher)> GetMany(IEnumerable<string> eans);
    }

    public sealed class IndexDbTitlePublisherProvider : ITitlePublisherProvider
    {
        public Dictionary<string, (string Title, string Publisher)> GetMany(IEnumerable<string> eans)
        {
            var result = new Dictionary<string, (string Title, string Publisher)>(StringComparer.Ordinal);
            var list = (eans ?? Enumerable.Empty<string>())
                       .Where(x => !string.IsNullOrWhiteSpace(x))
                       .Select(x => x.Trim())
                       .Distinct(StringComparer.Ordinal)
                       .ToList();
            if (list.Count == 0) return result;

            try
            {
                var api = new BookdbApi();
                var idx = api.GetIndexes(list); // dopasuj typ jeśli inny
                foreach (var i in idx)
                {
                    var ean = i?.Ean;
                    if (string.IsNullOrWhiteSpace(ean)) continue;

                    var title = i.Title ?? "";
                    var publisher = i.Publisher ?? "";
                    result[ean] = (title, publisher);
                }
            }
            catch
            {
                // w razie błędu – zostaw puste wartości
            }
            return result;
        }
    }
}
