using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AutoOrders.Domain;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using AutoOrders.Infrastructure.Providers;

namespace AutoOrders.Infrastructure.Export
{
    public static class ExcelOrderExporterNpoi
    {
        /// <param name="orders">Wynik z silnika</param>
        /// <param name="targetPath">Ścieżka do .xlsx</param>
        /// <param name="supplierName">Resolver: SupplierId -> nazwa/kod</param>
        /// <param name="storeName">Resolver: StoreId -> nazwa</param>
        /// <param name="meta">Opcjonalnie: batch provider Title/Publisher</param>
        public static void Save(IEnumerable<SupplierOrder> orders,
                                string targetPath,
                                Func<int, string> supplierName,
                                Func<int, string> storeName = null,
                                ITitlePublisherProvider meta = null)
        {
            var ordersList = (orders ?? Enumerable.Empty<SupplierOrder>())
                             .Where(o => o?.Lines != null && o.Lines.Count > 0)
                             .ToList();
            if (ordersList.Count == 0) throw new InvalidOperationException("Brak danych do eksportu.");

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath) ?? ".");

            // Zbierz wszystkie EAN-y i pobierz metadane jednorazowo
            var allEans = ordersList.SelectMany(o => o.Lines).Select(l => l.Ean).Distinct().ToList();
            var metaMap = meta?.GetMany(allEans)
                         ?? new Dictionary<string, (string Title, string Publisher)>(StringComparer.Ordinal);

            IWorkbook wb = new XSSFWorkbook();

            // style
            var bold = wb.CreateCellStyle();
            var boldFont = wb.CreateFont(); boldFont.IsBold = true; bold.SetFont(boldFont);
            var textStyle = wb.CreateCellStyle();
            textStyle.DataFormat = wb.CreateDataFormat().GetFormat("@"); // EAN jako tekst

            // Summary
            var shSum = wb.CreateSheet("Summary");
            var hdr = shSum.CreateRow(0);
            var h = new[] { "SupplierId", "Supplier", "Lines", "TotalQty" };
            for (int c = 0; c < h.Length; c++) { var cell = hdr.CreateCell(c); cell.SetCellValue(h[c]); cell.CellStyle = bold; }

            int rSum = 1;
            foreach (var o in ordersList.OrderBy(x => x.SupplierId))
            {
                var row = shSum.CreateRow(rSum++);
                row.CreateCell(0).SetCellValue(o.SupplierId);
                row.CreateCell(1).SetCellValue(supplierName?.Invoke(o.SupplierId) ?? o.SupplierId.ToString());
                row.CreateCell(2).SetCellValue(o.Lines.Count);
                row.CreateCell(3).SetCellValue(o.Lines.Sum(l => l.QtyPerStore.Values.Sum()));
            }
            for (int c = 0; c < h.Length; c++) shSum.AutoSizeColumn(c);

            // Arkusze per dostawca
            foreach (var o in ordersList)
            {
                var allStoreIds = o.Lines.SelectMany(l => l.QtyPerStore.Keys).Distinct().OrderBy(x => x).ToList();
                string sheetName = SafeSheetName($"{supplierName?.Invoke(o.SupplierId) ?? "Supplier"}_{o.SupplierId}");
                var sh = wb.CreateSheet(sheetName);

                // head: EAN | Title | Publisher | UnitPrice | TotalQty | Store...
                var headers = new List<string> { "EAN", "Title", "Publisher", "UnitPrice", "TotalQty" };
                headers.AddRange(allStoreIds.Select(id => storeName?.Invoke(id) ?? $"Store {id}"));

                var head = sh.CreateRow(0);
                for (int c = 0; c < headers.Count; c++)
                {
                    var cell = head.CreateCell(c);
                    cell.SetCellValue(headers[c]);
                    cell.CellStyle = bold;
                }

                int r = 1;
                foreach (var l in o.Lines.OrderBy(x => x.Ean))
                {
                    var row = sh.CreateRow(r++);

                    // EAN
                    var c0 = row.CreateCell(0); c0.SetCellValue(l.Ean ?? ""); c0.CellStyle = textStyle;

                    // Title/Publisher – z metaMap (fallback: l.Title / "")
                    var title = metaMap.TryGetValue(l.Ean, out var metaVal) ? (metaVal.Title ?? "") : (l.Title ?? "");
                    var publisher = metaMap.TryGetValue(l.Ean, out metaVal) ? (metaVal.Publisher ?? "") : "";

                    row.CreateCell(1).SetCellValue(title);
                    row.CreateCell(2).SetCellValue(publisher);

                    // Cena i sumy
                    row.CreateCell(3).SetCellValue((double)l.UnitPrice);
                    row.CreateCell(4).SetCellValue(l.QtyPerStore.Values.Sum());

                    // Sklepy
                    int col = 5;
                    foreach (var storeId in allStoreIds)
                    {
                        row.CreateCell(col++).SetCellValue(l.QtyPerStore.TryGetValue(storeId, out var q) ? q : 0);
                    }
                }

                for (int c = 0; c < Math.Min(headers.Count, 50); c++) sh.AutoSizeColumn(c);
            }

            using (var fs = File.Create(targetPath)) wb.Write(fs);
        }

        private static string SafeSheetName(string name)
        {
            var invalid = new[] { '\\', '/', '*', '[', ']', ':', '?' };
            var cleaned = new string((name ?? "").Where(ch => !invalid.Contains(ch)).ToArray());
            if (string.IsNullOrWhiteSpace(cleaned)) cleaned = "Sheet";
            return cleaned.Length > 31 ? cleaned.Substring(0, 31) : cleaned;
        }
    }
}
