using System;
using System.IO;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace AutoOrders.ConsoleApp
{
    public static class SampleExcelGeneratorNpoi
    {
        public static string CreateSampleExcel(string dir)
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"Import_{DateTime.Now:yyyyMMdd_HHmm}.xlsx");

            IWorkbook wb = new XSSFWorkbook();

            // Styl "tekst" (żeby EAN nie dostał notacji naukowej)
            var textStyle = wb.CreateCellStyle();
            textStyle.DataFormat = wb.CreateDataFormat().GetFormat("@");

            void AddSheet(string name, string[][] rows)
            {
                var sh = wb.CreateSheet(name);
                // nagłówki
                var header = new[] { "EAN", "Title", "Qty", "Price", "Priority", "SupplierCode" };
                var hr = sh.CreateRow(0);
                for (int c = 0; c < header.Length; c++)
                    hr.CreateCell(c).SetCellValue(header[c]);

                // dane
                for (int r = 0; r < rows.Length; r++)
                {
                    var row = sh.CreateRow(r + 1);
                    for (int c = 0; c < rows[r].Length; c++)
                    {
                        var cell = row.CreateCell(c);
                        cell.CellStyle = textStyle; // bezpiecznie jako tekst
                        cell.SetCellValue(rows[r][c] ?? "");
                    }
                }
                for (int c = 0; c < header.Length; c++) sh.AutoSizeColumn(c);
            }

            // Mocki
            AddSheet("Nowosci", new[]
            {
                new[] { "9788328700001", "Nowa powieść 1", "", "", "10", "" },
                new[] { "9788328700004", "Nowość – brak w A", "", "", "5",  "" },
            });

            AddSheet("Topka", new[]
            {
                new[] { "9788328700002", "Hit sprzedaży 2", "", "", "20", "" },
                new[] { "9788328700005", "Topka – brak w B", "", "", "15", "" },
            });

            AddSheet("Oferta_MUZA", new[]
            {
                new[] { "9788328700001", "Nowa powieść 1", "", "32.99", "", "MUZA" },
                new[] { "9788328700003", "Backlist MUZA",  "1", "19.90", "", "MUZA" },
            });

            AddSheet("Oferta_ZNAK", new[]
            {
                new[] { "9788328700010", "Backlist ZNAK 1", "1", "24.50", "", "ZNAK" },
            });

            AddSheet("Oferta_PWN", new[]
            {
                new[] { "9788328700020", "Backlist PWN 1", "1", "28.00", "", "PWN" },
            });

            AddSheet("Promocje", new[]
            {
                new[] { "9788328700003", "Backlist MUZA", "5", "17.90", "", "MUZA" },
            });

            using (var fs = File.Create(path)) wb.Write(fs);
            return path;
        }
    }
}
