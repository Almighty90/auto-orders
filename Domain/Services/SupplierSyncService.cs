using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AutoOrders.Infrastructure.Entities;
using AutoOrders.Infrastructure.Import;
using AutoOrders.Domain;

namespace AutoOrders.Infrastructure.Services
{
    public sealed class SupplierSyncService
    {
        private readonly AutoOrdersContext _db;
        public SupplierSyncService(AutoOrdersContext db) { _db = db; }

        public void SyncFromApi(
            IEnumerable<SuppliersApiImporter.ApiSupplier> apiSuppliers,
            string wholesalerAName,
            string wholesalerBName)
        {
            if (apiSuppliers == null) return;

            // słowniki ułatwiające dopasowanie
            var existing = _db.Suppliers.ToList();

            foreach (var api in apiSuppliers)
            {
                var name = (api.name ?? "").Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;

                // znajdź istniejącego: najpierw exact po Name, potem po Code (wyprowadzony z name)
                var codeFromName = ToCode(name);

                var s = existing.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                     ?? existing.FirstOrDefault(x => (x.Code ?? "").Equals(codeFromName, StringComparison.OrdinalIgnoreCase));

                // wyznacz typ (A/B/publisher)
                var type = GuessType(name, wholesalerAName, wholesalerBName);

                if (s == null)
                {
                    s = new Supplier
                    {
                        Name = name,
                        Code = codeFromName,   // prosty kod — można nadpisać ręcznie w DB
                        Type = type,
                        MinOrderValue = api.minOrderValue ?? 0m
                    };
                    _db.Suppliers.Add(s);
                    existing.Add(s);
                }
                else
                {
                    // aktualizacja pól (nie ruszamy Code jeśli jest ustawiony i różny)
                    s.Name = name;
                    if (string.IsNullOrWhiteSpace(s.Code)) s.Code = codeFromName;
                    s.Type = type;
                    s.MinOrderValue = api.minOrderValue ?? s.MinOrderValue;
                }
            }

            _db.SaveChanges();
        }

        private static SupplierType GuessType(string name, string aName, string bName)
        {
            if (!string.IsNullOrWhiteSpace(aName) &&
                name.Equals(aName, StringComparison.OrdinalIgnoreCase))
                return SupplierType.WholesalerA;

            if (!string.IsNullOrWhiteSpace(bName) &&
                name.Equals(bName, StringComparison.OrdinalIgnoreCase))
                return SupplierType.WholesalerB;

            return SupplierType.PublisherBacklist;
        }

        private static string ToCode(string name)
        {
            // "Wydawca Znak S.A." -> "WYDAWCASZNAKSA" (tylko litery/cyfry, upper)
            var arr = name.ToUpperInvariant().ToCharArray();
            var kept = new List<char>(arr.Length);
            foreach (var ch in arr)
                if (char.IsLetterOrDigit(ch)) kept.Add(ch);
            return new string(kept.ToArray());
        }
    }
}
