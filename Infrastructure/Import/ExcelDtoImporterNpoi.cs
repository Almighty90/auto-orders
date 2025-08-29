using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AutoOrders.Domain;
using AutoOrders.Infrastructure;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace AutoOrders.Infrastructure.Import
{
    public sealed class ExcelDtoImporterNpoi
    {
        private readonly AutoOrdersContext _db;
        public ExcelDtoImporterNpoi(AutoOrdersContext db) { _db = db; }

        public ImportDtoResult Parse(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException(path);
            var res = new ImportDtoResult();

            using (var fs = File.OpenRead(path))
            {
                IWorkbook wb = new XSSFWorkbook(fs);

                for (int i = 0; i < wb.NumberOfSheets; i++)
                {
                    var sh = wb.GetSheetAt(i);
                    if (sh == null || sh.PhysicalNumberOfRows == 0) continue;
                    var name = (sh.SheetName ?? "").Trim();

                    if (name.Equals("Nowosci", StringComparison.OrdinalIgnoreCase))
                        res.Stable.AddRange(ReadStable(sh, StableSource.Nowosci));
                    else if (name.Equals("Topka", StringComparison.OrdinalIgnoreCase))
                        res.Stable.AddRange(ReadStable(sh, StableSource.Topka));
                    else if (name.StartsWith("Oferta_", StringComparison.OrdinalIgnoreCase))
                        res.Backlist.AddRange(ReadBacklist(sh, InferSupplierIdFromSheet(name)));
                    else if (name.Equals("Promocje", StringComparison.OrdinalIgnoreCase))
                        res.Promotions.AddRange(ReadPromotions(sh));
                    else
                        res.SkippedSheets.Add(name);
                }
            }

            // wyznacz overlapy: jeśli EAN ze stałych występuje w backlist u konkretnego wydawcy,
            // ustawiamy IsOverlapWithBacklist + BacklistSupplierId = wydawca
            var backlistPairs = res.Backlist.Select(b => (b.Ean, b.SupplierId)).Distinct().ToHashSet();
            foreach (var sd in res.Stable)
            {
                var key = (sd.Ean, sd.BacklistSupplierId ?? 0);
                var match = res.Backlist.Any(b => b.Ean == sd.Ean);
                if (match)
                {
                    // Jeśli EAN jest u wielu wydawców, wybierz pierwszego z pliku (albo tu możesz dorobić regułę)
                    var pubId = res.Backlist.First(b => b.Ean == sd.Ean).SupplierId;
                    sd.IsOverlapWithBacklist = true;
                    sd.BacklistSupplierId = pubId;
                }
            }

            return res;
        }

        // --- helpers ---

        private IEnumerable<StableDemand> ReadStable(ISheet sh, StableSource source)
        {
            var headers = Headers(sh);
            int last = sh.LastRowNum;

            for (int r = 1; r <= last; r++)
            {
                var row = sh.GetRow(r);
                if (row == null) continue;

                int storeId = ParseInt(Get(row, headers, "StoreId")) ?? 1;
                var ean = (Get(row, headers, "EAN") ?? "").Replace(" ", "");
                int qty = ParseInt(Get(row, headers, "Qty")) ?? 0;
                if (!IsEan(ean)) continue;

                yield return new StableDemand
                {
                    StoreId = storeId,
                    Ean = ean,
                    Qty = qty,
                    Source = source,
                    IsOverlapWithBacklist = false,
                    BacklistSupplierId = null
                };
            }
        }

        private IEnumerable<BacklistDemand> ReadBacklist(ISheet sh, int supplierId)
        {
            var headers = Headers(sh);
            int last = sh.LastRowNum;

            for (int r = 1; r <= last; r++)
            {
                var row = sh.GetRow(r);
                if (row == null) continue;

                int storeId = ParseInt(Get(row, headers, "StoreId")) ?? 1;
                var ean = (Get(row, headers, "EAN") ?? "").Replace(" ", "");
                if (!IsEan(ean)) continue;

                int qty = ParseInt(Get(row, headers, "Qty")) ?? 0;
                if (qty <= 0) continue;

                yield return new BacklistDemand
                {
                    StoreId = storeId,
                    Ean = ean,
                    SupplierId = supplierId,
                    Qty = qty
                };
            }
        }

        private IEnumerable<PromotionDemand> ReadPromotions(ISheet sh)
        {
            var headers = Headers(sh);
            int last = sh.LastRowNum;

            for (int r = 1; r <= last; r++)
            {
                var row = sh.GetRow(r);
                if (row == null) continue;

                int storeId = ParseInt(Get(row, headers, "StoreId")) ?? 1;
                var ean = (Get(row, headers, "EAN") ?? "").Replace(" ", "");
                if (!IsEan(ean)) continue;

                int qty = ParseInt(Get(row, headers, "Qty")) ?? 0;
                if (qty <= 0) continue;

                // dostawca z kolumny SupplierCode -> SupplierId
                var code = (Get(row, headers, "SupplierCode") ?? "").Trim();
                int supplierId = !string.IsNullOrEmpty(code)
                    ? _db.Suppliers.Where(s => s.Code == code).Select(s => s.SupplierId).FirstOrDefault()
                    : _db.Suppliers.Where(s => s.Type == SupplierType.PublisherBacklist).Select(s => s.SupplierId).FirstOrDefault(); // fallback: pierwszy wydawca

                if (supplierId == 0) continue;

                yield return new PromotionDemand
                {
                    StoreId = storeId,
                    Ean = ean,
                    SupplierId = supplierId,
                    Qty = qty
                };
            }
        }

        private int InferSupplierIdFromSheet(string sheetName)
        {
            var TEST = _db.Suppliers.ToList();
            // "Oferta_MUZA" -> MUZA
            var code = sheetName.Substring("Oferta_".Length).Trim();
            return _db.Suppliers.Where(s => s.Code == code).Select(s => s.SupplierId).FirstOrDefault();
        }

        // util
        private static Dictionary<string, int> Headers(ISheet sh)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var row = sh.GetRow(0);
            if (row == null) return map;
            for (int c = row.FirstCellNum; c < row.LastCellNum; c++)
            {
                var name = row.GetCell(c)?.ToString()?.Trim();
                if (!string.IsNullOrEmpty(name) && !map.ContainsKey(name)) map[name] = c;
            }
            return map;
        }
        private static string Get(IRow row, Dictionary<string, int> headers, string col)
        {
            if (!headers.TryGetValue(col, out int idx)) return "";
            var cell = row.GetCell(idx);
            return cell?.ToString()?.Trim() ?? "";
        }
        private static int? ParseInt(string s)
            => int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : (int?)null;
        private static bool IsEan(string e) => e.Length == 13 && e.All(char.IsDigit);
    }

    public sealed class ImportDtoResult
    {
        public List<StableDemand> Stable { get; } = new List<StableDemand>();
        public List<BacklistDemand> Backlist { get; } = new List<BacklistDemand>();
        public List<PromotionDemand> Promotions { get; } = new List<PromotionDemand>();
        public List<string> SkippedSheets { get; } = new List<string>();
    }
}
