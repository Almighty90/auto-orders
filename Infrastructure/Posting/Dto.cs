using System;
using System.Collections.Generic;
using System.Globalization;

namespace AutoOrders.Infrastructure.Posting
{
    public sealed class PostOrderDto
    {
        public string SupplierName { get; set; }
        public string StoreName { get; set; }
        public string OrderSymbol { get; set; }
        public string Status { get; set; }           // np. "Prepared"
        public string SourceType { get; set; }       // "NetworkOrders"/"Backlist"/"Stable" itp.
        public DateTime GeneratedAt { get; set; }    // UTC
        public int? RealizationIsoYear { get; set; } // opcjonalnie
        public int? RealizationIsoWeek { get; set; } // opcjonalnie
        public List<PostOrderLineDto> Lines { get; set; } = new List<PostOrderLineDto>();
    }

    public sealed class PostOrderLineDto
    {
        public string Ean { get; set; }
        public string Title { get; set; }
        public int Qty { get; set; }
        public decimal? Price { get; set; } // może być null
    }

    internal static class IsoWeekHelper
    {
        public static void GetIsoYearWeek(DateTime utcNow, out int year, out int week)
        {
            var cal = CultureInfo.InvariantCulture.Calendar;
            var dow = cal.GetDayOfWeek(utcNow);
            if (dow >= DayOfWeek.Monday && dow <= DayOfWeek.Wednesday)
                utcNow = utcNow.AddDays(3);

            year = utcNow.Year;
            week = cal.GetWeekOfYear(utcNow, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
        }
    }
}
