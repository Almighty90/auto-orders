using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AutoOrders.Domain;
using AutoOrders.Infrastructure.Entities;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace AutoOrders.Infrastructure.Import
{
    public sealed class ExcelInputListImporterNpoi
    {
        private readonly AutoOrdersContext _db;
        private int _whA, _whB;

        public ExcelInputListImporterNpoi(AutoOrdersContext db)
        {
            _db = db;
            _whA = _db.Suppliers.Where(s => s.Type == SupplierType.WholesalerA).Select(s => s.SupplierId).First();
            _whB = _db.Suppliers.Where(s => s.Type == SupplierType.WholesalerB).Select(s => s.SupplierId).First();
        }

        public ImportResult ImportWorkbook(string path, string uploadedByUserId = "console")
        {
            if (!File.Exists(path)) throw new FileNotFoundException(path);

            var result = new ImportResult { FilePath = path };

            using (var fs = File.OpenRead(path))
            {
                IWorkbook wb = new XSSFWorkbook(fs);

                // najpierw dostępność (jeśli jest), żeby silnik miał od razu wpisy w katalogu hurtowni
                var shAvail = wb.GetSheet("Dostepnosc");
                if (shAvail != null) ApplyAvailabilitySheet(shAvail, result);

                for (int i = 0; i < wb.NumberOfSheets; i++)
                {
                    var sh = wb.GetSheetAt(i);
                    if (sh == null || sh.SheetName.Equals("Dostepnosc", StringComparison.OrdinalIgnoreCase)) continue;
                    if (sh.PhysicalNumberOfRows == 0) continue;

                    var name = (sh.SheetName ?? "").Trim();
                    if (name.Equals("Nowosci", StringComparison.OrdinalIgnoreCase))
                        result.NowosciListId = ImportSheet(sh, InputListType.Nowosci, "Nowości", uploadedByUserId);
                    else if (name.Equals("Topka", StringComparison.OrdinalIgnoreCase))
                        result.TopkaListId = ImportSheet(sh, InputListType.Topka, "Topka", uploadedByUserId);
                    else if (name.StartsWith("Oferta_", StringComparison.OrdinalIgnoreCase))
                        result.OfferListIds.Add(ImportSheet(sh, InputListType.OfertaWydawcy, name, uploadedByUserId));
                    else if (name.Equals("Promocje", StringComparison.OrdinalIgnoreCase))
                        result.PromocjeListId = ImportSheet(sh, InputListType.Promocja, "Promocje", uploadedByUserId);
                    else
                        result.SkippedSheets.Add(name);
                }
            }

            return result;
        }

        private int ImportSheet(ISheet sh, InputListType type, string displayName, string userId)
        {
            var list = new InputList
            {
                Type = type,
                Name = $"{displayName} {DateTime.Now:yyyy-MM-dd HH:mm}",
                UploadedAt = DateTime.Now,
                UploadedByUserId = userId,
                Items = new List<InputListItem>()
            };

            var headers = ReadHeaders(sh);
            int last = sh.LastRowNum;

            for (int r = 1; r <= last; r++)
            {
                var row = sh.GetRow(r);
                if (row == null) continue;

                string Get(string col)
                {
                    if (!headers.TryGetValue(col, out int idx)) return "";
                    var cell = row.GetCell(idx);
                    return cell == null ? "" : CellString(cell);
                }

                var ean = (Get("EAN") ?? "").Replace(" ", "");
                if (string.IsNullOrWhiteSpace(ean)) continue;
                if (ean.Length != 13 || !ean.All(char.IsDigit)) continue;

                var title = Get("Title");
                int? priority = ParseInt(Get("Rank"));  // dla Topki (opcjonalnie)
                decimal? price = ParseDecimal(Get("Price"));

                list.Items.Add(new InputListItem
                {
                    Ean = ean,
                    Title = string.IsNullOrWhiteSpace(title) ? null : title,
                    Priority = priority,
                    OfferPrice = price
                });
            }

            _db.InputLists.Add(list);
            _db.SaveChanges();
            return list.ListId;
        }

        private void ApplyAvailabilitySheet(ISheet sh, ImportResult result)
        {
            var headers = ReadHeaders(sh);
            int last = sh.LastRowNum;

            for (int r = 1; r <= last; r++)
            {
                var row = sh.GetRow(r);
                if (row == null) continue;

                string Get(string col)
                {
                    if (!headers.TryGetValue(col, out int idx)) return "";
                    var cell = row.GetCell(idx);
                    return cell == null ? "" : CellString(cell);
                }

                var ean = (Get("EAN") ?? "").Replace(" ", "");
                if (string.IsNullOrWhiteSpace(ean) || ean.Length != 13 || !ean.All(char.IsDigit)) continue;

                bool a = Get("A") == "1";
                bool b = Get("B") == "1";

                UpsertCatalog(_whA, ean, a);
                UpsertCatalog(_whB, ean, b);
            }
            _db.SaveChanges();
            result.AppliedAvailability = true;
        }

        private void UpsertCatalog(int supplierId, string ean, bool available)
        {
            var row = _db.SupplierCatalog.FirstOrDefault(c => c.SupplierId == supplierId && c.Ean == ean);
            if (available)
            {
                if (row == null)
                {
                    _db.SupplierCatalog.Add(new SupplierCatalog
                    {
                        SupplierId = supplierId,
                        Ean = ean,
                        Title = ean,
                        OfferPrice = 0m,
                        IsActive = true
                    });
                }
                else
                {
                    row.IsActive = true;
                }
            }
            else
            {
                if (row != null) row.IsActive = false;
            }
        }

        // helpers
        private static Dictionary<string, int> ReadHeaders(ISheet sh)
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

        private static string CellString(ICell cell)
        {
            switch (cell.CellType)
            {
                case CellType.String: return cell.StringCellValue?.Trim() ?? "";
                case CellType.Numeric:
                    if (DateUtil.IsCellDateFormatted(cell))
                        return cell.DateCellValue.Value.ToString("yyyy-MM-dd");
                    return cell.NumericCellValue.ToString(CultureInfo.InvariantCulture);
                case CellType.Boolean: return cell.BooleanCellValue ? "1" : "0";
                case CellType.Formula: return cell.ToString();
                default: return "";
            }
        }

        private static int? ParseInt(string s)
            => int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : (int?)null;

        private static decimal? ParseDecimal(string s)
            => decimal.TryParse((s ?? "").Trim().Replace(",", "."), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : (decimal?)null;
    }

    public sealed class ImportResult
    {
        public string FilePath { get; set; }
        public int? NowosciListId { get; set; }
        public int? TopkaListId { get; set; }
        public int? PromocjeListId { get; set; }
        public List<int> OfferListIds { get; set; } = new List<int>();
        public List<string> SkippedSheets { get; set; } = new List<string>();
        public bool AppliedAvailability { get; set; }
    }
}
