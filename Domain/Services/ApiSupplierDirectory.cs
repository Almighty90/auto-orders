// Infrastructure/Services/ApiSupplierDirectory.cs
using System;
using System.Collections.Generic;
using System.Linq;
using AutoOrders.Domain;

namespace AutoOrders.Infrastructure.Services
{
    // DTO z Twojego endpointu /suppliers
    public sealed class ApiSupplierDto
    {
        public string name { get; set; }
        public decimal? minOrderValue { get; set; }
        public string extra1 { get; set; }
        public string extra2 { get; set; }
        public string extra3 { get; set; }
    }



    /// <summary>
    /// Katalog dostawców oparty na danych z API.
    /// Nadaje stabilne, lokalne ID (inkrementowane) dla każdego dostawcy z API,
    /// rozpoznaje hurtownie A/B po nazwach konfiguracyjnych
    /// oraz zwraca minima logistyczne dla wszystkich dostawców (w tym wydawców).
    /// </summary>
    public sealed class ApiSupplierDirectory : IWholesalerDirectory, ISupplierDirectory
    {
        private readonly Dictionary<int, string> _idToName = new Dictionary<int, string>();
        private readonly Dictionary<string, int> _nameToId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, decimal> _minById = new Dictionary<int, decimal>();
        private readonly Dictionary<int, SupplierType> _typeById = new Dictionary<int, SupplierType>();

        private readonly int _whAId;
        private readonly int _whBId;


        // helper w ApiSupplierDirectory lub osobno
        public static IDictionary<string, string> ParseAliases(string csv)
        {
            // format: "Dressler=Dressler Dublin|DDP=DDP SA"
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(csv)) return map;
            var pairs = csv.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in pairs)
            {
                var eq = p.IndexOf('=');
                if (eq > 0 && eq < p.Length - 1)
                {
                    var k = p.Substring(0, eq).Trim();
                    var v = p.Substring(eq + 1).Trim();
                    if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                        map[k] = v;
                }
            }
            return map;
        }


        // ApiSupplierDirectory.cs
        public int? TryResolveIdByLabel(string label, IDictionary<string, string> aliases = null)
        {
            if (string.IsNullOrWhiteSpace(label)) return null;
            var lab = label.Trim();

            // 0) aliasy z configu (np. "Dressler" => "Dressler Dublin")
            if (aliases != null && aliases.Count > 0 && aliases.TryGetValue(lab, out var canonical) && !string.IsNullOrWhiteSpace(canonical))
                return TryGetIdByName(canonical);

            // 1) dokładnie (case-insensitive)
            if (_nameToId.TryGetValue(lab, out var exactId))
                return exactId;

            // 2) contains (np. "Dressler" znajdzie "Dressler Dublin")
            foreach (var kv in _nameToId)
                if (kv.Key.IndexOf(lab, StringComparison.OrdinalIgnoreCase) >= 0)
                    return kv.Value;

            // 3) startswith
            foreach (var kv in _nameToId)
                if (kv.Key.StartsWith(lab, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;

            // 4) endswith
            foreach (var kv in _nameToId)
                if (kv.Key.EndsWith(lab, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;

            return null;
        }

        public ApiSupplierDirectory(IEnumerable<ApiSupplierDto> apiSuppliers, string wholesalerAName, string wholesalerBName)
        {
            if (apiSuppliers == null) throw new ArgumentNullException(nameof(apiSuppliers));

            int nextId = 1;
            // Najpierw wprowadź A i B, żeby miały stałe ID jeśli są obecne
            if (!string.IsNullOrWhiteSpace(wholesalerAName))
            {
                _whAId = Ensure(wholesalerAName.Trim(), ref nextId, SupplierType.WholesalerA, 0m);
            }
            if (!string.IsNullOrWhiteSpace(wholesalerBName))
            {
                _whBId = Ensure(wholesalerBName.Trim(), ref nextId, SupplierType.WholesalerB, 0m);
            }

            // Reszta z API
            foreach (var s in apiSuppliers)
            {
                if (string.IsNullOrWhiteSpace(s.name)) continue;
                var nm = s.name.Trim();

                // jeśli to jest A/B, zaktualizuj minimum (jeśli API je podało)
                if (_nameToId.ContainsKey(nm))
                {
                    var id = _nameToId[nm];
                    _minById[id] = (s.minOrderValue ?? _minById.GetValueOrDefault(id, 0m));
                    continue;
                }

                // zwykły dostawca (domyślnie wydawca/backlist)
                var idNew = Ensure(nm, ref nextId, SupplierType.PublisherBacklist, s.minOrderValue ?? 0m);
            }
        }

        private int Ensure(string name, ref int nextId, SupplierType type, decimal min)
        {
            if (_nameToId.TryGetValue(name, out var id))
            {
                _typeById[id] = type;             // podbij typ (np. gdy API najpierw dodało jako wydawcę, a potem rozpoznaliśmy A/B)
                _minById[id] = Math.Max(_minById.GetValueOrDefault(id, 0m), min);
                return id;
            }

            id = nextId++;
            _nameToId[name] = id;
            _idToName[id] = name;
            _typeById[id] = type;
            _minById[id] = min;
            return id;
        }

        // === IWholesalerDirectory ===
        public int GetWholesalerAId() => _whAId;
        public int GetWholesalerBId() => _whBId;

        // === ISupplierDirectory ===
        public decimal GetMinOrderValue(int supplierId)
            => _minById.TryGetValue(supplierId, out var v) ? v : 0m;

        // ——— HELPERY (użyteczne poza interfejsami) ———
        public string GetName(int supplierId)
            => _idToName.TryGetValue(supplierId, out var n) ? n : null;

        public SupplierType GetType(int supplierId)
            => _typeById.TryGetValue(supplierId, out var t) ? t : SupplierType.PublisherBacklist;

        public int? TryGetIdByName(string supplierName)
            => _nameToId.TryGetValue(supplierName ?? "", out var id) ? (int?)id : null;
    }

    internal static class DictExt
    {
        public static TValue GetValueOrDefault<TKey, TValue>(this IDictionary<TKey, TValue> d, TKey key, TValue def = default(TValue))
            => d != null && d.TryGetValue(key, out var v) ? v : def;
    }
}
