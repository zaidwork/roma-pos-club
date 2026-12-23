using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using iTextSharp.text;
using iTextSharp.text.pdf;
using DoubleShoter.Models;
using DoubleShoter.ViewModels;

namespace DoubleShoter.Helpers
{
    public static class ReportExporter
    {
        static ReportExporter()
        {
            try
            {
                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            }
            catch { }
        }
        private static BaseFont? _cachedArabicBaseFont;

        private static string InvNum(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        // ----------------------------------------------------
        // PDF Font Loading (Arial / Tahoma supporting Arabic)
        // ----------------------------------------------------
        private static Font GetArabicFont(float size, int style = Font.NORMAL, BaseColor? color = null)
        {
            if (_cachedArabicBaseFont == null)
            {
                string fontPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "arial.ttf");
                if (!File.Exists(fontPath))
                {
                    fontPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "tahoma.ttf");
                }
                try
                {
                    _cachedArabicBaseFont = BaseFont.CreateFont(fontPath, BaseFont.IDENTITY_H, BaseFont.EMBEDDED);
                }
                catch { }
            }

            if (_cachedArabicBaseFont != null)
                return new Font(_cachedArabicBaseFont, size, style, color ?? BaseColor.BLACK);

            return new Font(Font.FontFamily.HELVETICA, size, style, color ?? BaseColor.BLACK);
        }

        private static PdfPCell CreateArabicCell(string text, Font font, int alignment = Element.ALIGN_CENTER, BaseColor? bg = null, int colspan = 1)
        {
            var cell = new PdfPCell(new Phrase(text, font));
            cell.RunDirection = PdfWriter.RUN_DIRECTION_RTL;
            cell.HorizontalAlignment = alignment;
            cell.VerticalAlignment = Element.ALIGN_MIDDLE;
            cell.Colspan = colspan;
            cell.PaddingTop = 7;
            cell.PaddingBottom = 7;
            cell.PaddingLeft = 5;
            cell.PaddingRight = 5;
            cell.BorderColor = new BaseColor(229, 216, 204); // #E5D8CC Ivory Tan border
            if (bg != null) cell.BackgroundColor = bg;
            return cell;
        }

        private static void AddSectionHeader(Document document, string text, Font font)
        {
            var table = new PdfPTable(1);
            table.WidthPercentage = 100;
            table.SpacingBefore = 10;
            table.SpacingAfter = 8;
            table.RunDirection = PdfWriter.RUN_DIRECTION_RTL;
            
            var cell = CreateArabicCell(text, font, Element.ALIGN_LEFT);
            cell.Border = PdfPCell.NO_BORDER;
            cell.PaddingLeft = 0;
            cell.PaddingRight = 0;
            table.AddCell(cell);
            
            document.Add(table);
        }

        // ----------------------------------------------------
        // 1. Export Sales Report to PDF
        // ----------------------------------------------------
        public static void ExportSalesReportPdf(
            string filePath, 
            DateTime fromDate, 
            DateTime toDate, 
            double totalSales, 
            double totalDiscounts,
            double cashSales, 
            double cardSales, 
            int totalOrdersCount, 
            List<ItemSaleSummary> itemSales, 
            List<ShiftReportRow> shiftReports)
        {
            // Colors matching the Roma Burgundy & Ivory design palette
            var coffeeDeep = new BaseColor(59, 11, 20);      // #3B0B14 Deep Burgundy
            var coffeeWarm = new BaseColor(114, 47, 55);     // #722F37 Burgundy
            var coffeeCream = new BaseColor(250, 247, 242);  // #FAF7F2 Warm Ivory
            var successColor = new BaseColor(45, 106, 79);   // #2D6A4F
            var alertColor = new BaseColor(164, 22, 26);     // #A4161A
            var white = BaseColor.WHITE;

            var titleFont = GetArabicFont(18, Font.BOLD, coffeeDeep);
            var headerFont = GetArabicFont(11, Font.BOLD, white);
            var sectionFont = GetArabicFont(14, Font.BOLD, coffeeDeep);
            var boldFont = GetArabicFont(10, Font.BOLD, coffeeDeep);
            var regularFont = GetArabicFont(10, Font.NORMAL, coffeeDeep);
            var redBoldFont = GetArabicFont(10, Font.BOLD, alertColor);
            var greenBoldFont = GetArabicFont(10, Font.BOLD, successColor);

            using (var stream = new FileStream(filePath, FileMode.Create))
            {
                var document = new Document(PageSize.A4, 30, 30, 40, 30);
                PdfWriter writer = PdfWriter.GetInstance(document, stream);
                document.Open();

                // Title and Header
                var titleTable = new PdfPTable(1);
                titleTable.WidthPercentage = 100;
                titleTable.SpacingAfter = 15;
                titleTable.RunDirection = PdfWriter.RUN_DIRECTION_RTL;
                
                var titleCell = CreateArabicCell("☕ ROMA Cafe", GetArabicFont(22, Font.BOLD, coffeeDeep), Element.ALIGN_CENTER);
                titleCell.Border = PdfPCell.NO_BORDER;
                titleTable.AddCell(titleCell);

                var subtitleCell = CreateArabicCell("تقرير المبيعات وجرد الحسابات التفصيلي", titleFont, Element.ALIGN_CENTER);
                subtitleCell.Border = PdfPCell.NO_BORDER;
                titleTable.AddCell(subtitleCell);

                var dateCell = CreateArabicCell($"الفترة: من {fromDate:yyyy-MM-dd} إلى {toDate:yyyy-MM-dd} | تاريخ التصدير: {DateTime.Now:yyyy-MM-dd HH:mm:ss}", GetArabicFont(11, Font.NORMAL, coffeeWarm), Element.ALIGN_CENTER);
                dateCell.Border = PdfPCell.NO_BORDER;
                titleTable.AddCell(dateCell);

                document.Add(titleTable);

                // Divider line
                var line = new Paragraph(new Chunk(new iTextSharp.text.pdf.draw.LineSeparator(1f, 100f, coffeeWarm, Element.ALIGN_CENTER, -5)));
                line.SpacingAfter = 15;
                document.Add(line);

                // Section 1: Summary Cards
                AddSectionHeader(document, "أولاً: الملخص العام للفترة", sectionFont);

                var summaryTable = new PdfPTable(5);
                summaryTable.WidthPercentage = 100;
                summaryTable.SetWidths(new float[] { 1f, 1f, 1f, 1f, 1.2f });
                summaryTable.SpacingAfter = 20;
                summaryTable.RunDirection = PdfWriter.RUN_DIRECTION_RTL;

                summaryTable.AddCell(CreateArabicCell("إجمالي المبيعات الصافي", boldFont, bg: coffeeCream));
                summaryTable.AddCell(CreateArabicCell("إجمالي الخصومات", boldFont, bg: coffeeCream));
                summaryTable.AddCell(CreateArabicCell("مبيعات كاش", boldFont, bg: coffeeCream));
                summaryTable.AddCell(CreateArabicCell("مبيعات بطاقة", boldFont, bg: coffeeCream));
                summaryTable.AddCell(CreateArabicCell("الطلبات المنجزة", boldFont, bg: coffeeCream));

                summaryTable.AddCell(CreateArabicCell($"{totalSales:F2} ₪", GetArabicFont(11, Font.BOLD, coffeeDeep)));
                summaryTable.AddCell(CreateArabicCell($"{totalDiscounts:F2} ₪", GetArabicFont(11, Font.BOLD, alertColor)));
                summaryTable.AddCell(CreateArabicCell($"{cashSales:F2} ₪", GetArabicFont(11, Font.BOLD, successColor)));
                summaryTable.AddCell(CreateArabicCell($"{cardSales:F2} ₪", GetArabicFont(11, Font.BOLD, coffeeWarm)));
                summaryTable.AddCell(CreateArabicCell($"{totalOrdersCount}", GetArabicFont(11, Font.BOLD, coffeeDeep)));

                document.Add(summaryTable);

                // Section 2: Cashier Performance Stats (Calculated on the fly from shifts)
                AddSectionHeader(document, "ثانياً: إحصائيات المبيعات لكل موظف", sectionFont);

                var cashierGroup = shiftReports
                    .GroupBy(s => s.CashierName)
                    .Select(g => new
                    {
                        CashierName = g.Key,
                        ShiftsCount = g.Count(),
                        TotalCashSales = g.Sum(s => s.CashSales),
                        TotalCardSales = g.Sum(s => s.CardSales),
                        TotalExpenses = g.Sum(s => s.TotalExpenses),
                        TotalSales = g.Sum(s => s.CashSales + s.CardSales),
                        TotalDiscrepancy = g.Sum(s => s.Discrepancy ?? 0.0)
                    }).ToList();

                var cashierTable = new PdfPTable(6);
                cashierTable.WidthPercentage = 100;
                cashierTable.SetWidths(new float[] { 1.2f, 0.8f, 1f, 1f, 1f, 1.2f });
                cashierTable.SpacingAfter = 20;
                cashierTable.RunDirection = PdfWriter.RUN_DIRECTION_RTL;

                cashierTable.AddCell(CreateArabicCell("الموظف (الكاشير)", headerFont, bg: coffeeDeep));
                cashierTable.AddCell(CreateArabicCell("الورديات", headerFont, bg: coffeeDeep));
                cashierTable.AddCell(CreateArabicCell("مبيعات كاش", headerFont, bg: coffeeDeep));
                cashierTable.AddCell(CreateArabicCell("مبيعات بطاقة", headerFont, bg: coffeeDeep));
                cashierTable.AddCell(CreateArabicCell("المصاريف", headerFont, bg: coffeeDeep));
                cashierTable.AddCell(CreateArabicCell("عجز/زيادة الورديات", headerFont, bg: coffeeDeep));

                foreach (var cashr in cashierGroup)
                {
                    cashierTable.AddCell(CreateArabicCell(cashr.CashierName, boldFont));
                    cashierTable.AddCell(CreateArabicCell(cashr.ShiftsCount.ToString(), regularFont));
                    cashierTable.AddCell(CreateArabicCell($"{cashr.TotalCashSales:F1} ₪", regularFont));
                    cashierTable.AddCell(CreateArabicCell($"{cashr.TotalCardSales:F1} ₪", regularFont));
                    cashierTable.AddCell(CreateArabicCell($"{cashr.TotalExpenses:F1} ₪", regularFont));

                    Font discFont = regularFont;
                    string discText = $"{cashr.TotalDiscrepancy:F1} ₪";
                    if (cashr.TotalDiscrepancy < -0.01)
                    {
                        discFont = redBoldFont;
                        discText = $"عجز: {Math.Abs(cashr.TotalDiscrepancy):F1} ₪ ⚠️";
                    }
                    else if (cashr.TotalDiscrepancy > 0.01)
                    {
                        discFont = greenBoldFont;
                        discText = $"زيادة: {cashr.TotalDiscrepancy:F1} ₪ ✅";
                    }
                    cashierTable.AddCell(CreateArabicCell(discText, discFont));
                }

                if (cashierGroup.Count == 0)
                {
                    cashierTable.AddCell(CreateArabicCell("لا يوجد سجلات موظفين في هذه الفترة", regularFont, colspan: 6));
                }

                document.Add(cashierTable);

                // Section 3: Best Selling Products
                AddSectionHeader(document, "ثالثاً: المنتجات الأكثر مبيعاً والأكثر إيراداً", sectionFont);

                var productTable = new PdfPTable(4);
                productTable.WidthPercentage = 100;
                productTable.SetWidths(new float[] { 0.5f, 1.8f, 1f, 1.2f });
                productTable.SpacingAfter = 20;
                productTable.RunDirection = PdfWriter.RUN_DIRECTION_RTL;

                productTable.AddCell(CreateArabicCell("م", headerFont, bg: coffeeDeep));
                productTable.AddCell(CreateArabicCell("المنتج", headerFont, bg: coffeeDeep));
                productTable.AddCell(CreateArabicCell("الكمية المباعة", headerFont, bg: coffeeDeep));
                productTable.AddCell(CreateArabicCell("إجمالي الإيرادات", headerFont, bg: coffeeDeep));

                int idx = 1;
                foreach (var prod in itemSales)
                {
                    var bg = (idx % 2 == 0) ? coffeeCream : white;
                    productTable.AddCell(CreateArabicCell(idx.ToString(), regularFont, bg: bg));
                    productTable.AddCell(CreateArabicCell(prod.ProductNameAr, boldFont, Element.ALIGN_LEFT, bg: bg));
                    productTable.AddCell(CreateArabicCell(prod.QuantitySold.ToString(), regularFont, bg: bg));
                    productTable.AddCell(CreateArabicCell($"{prod.TotalRevenue:F2} ₪", boldFont, bg: bg));
                    idx++;
                }

                if (itemSales.Count == 0)
                {
                    productTable.AddCell(CreateArabicCell("لا توجد مبيعات منتجات مسجلة في هذه الفترة", regularFont, colspan: 4));
                }

                document.Add(productTable);

                // Footer signature or info
                var footerTable = new PdfPTable(1);
                footerTable.WidthPercentage = 100;
                footerTable.RunDirection = PdfWriter.RUN_DIRECTION_RTL;
                var footerCell = CreateArabicCell("تم استخراج التقرير تلقائياً بواسطة نظام ROMA Cafe لإدارة المقاهي", GetArabicFont(9, Font.ITALIC, coffeeWarm), Element.ALIGN_CENTER);
                footerCell.Border = PdfPCell.NO_BORDER;
                footerTable.AddCell(footerCell);
                document.Add(footerTable);

                document.Close();
            }
        }

        // ----------------------------------------------------
        // 2. Export Inventory Report to PDF
        // ----------------------------------------------------
        public static void ExportInventoryReportPdf(string filePath, List<InventoryItem> inventoryItems)
        {
            var coffeeDeep = new BaseColor(59, 11, 20);      // #3B0B14 Deep Burgundy
            var coffeeWarm = new BaseColor(114, 47, 55);     // #722F37 Burgundy
            var coffeeCream = new BaseColor(250, 247, 242);  // #FAF7F2 Warm Ivory
            var alertBg = new BaseColor(253, 226, 228);      // Soft red background (#FDE2E4)
            var alertColor = new BaseColor(164, 22, 26);     // #A4161A
            var successColor = new BaseColor(45, 106, 79);   // #2D6A4F
            var white = BaseColor.WHITE;

            var titleFont = GetArabicFont(18, Font.BOLD, coffeeDeep);
            var headerFont = GetArabicFont(11, Font.BOLD, white);
            var boldFont = GetArabicFont(10, Font.BOLD, coffeeDeep);
            var regularFont = GetArabicFont(10, Font.NORMAL, coffeeDeep);
            var redBoldFont = GetArabicFont(10, Font.BOLD, alertColor);
            var greenBoldFont = GetArabicFont(10, Font.BOLD, successColor);

            int lowStockCount = inventoryItems.Count(item => item.IsLowStock);

            using (var stream = new FileStream(filePath, FileMode.Create))
            {
                var document = new Document(PageSize.A4, 35, 35, 40, 35);
                PdfWriter writer = PdfWriter.GetInstance(document, stream);
                document.Open();

                // Title
                var titleTable = new PdfPTable(1);
                titleTable.WidthPercentage = 100;
                titleTable.SpacingAfter = 15;
                titleTable.RunDirection = PdfWriter.RUN_DIRECTION_RTL;

                var titleCell = CreateArabicCell("☕ ROMA Cafe", GetArabicFont(22, Font.BOLD, coffeeDeep), Element.ALIGN_CENTER);
                titleCell.Border = PdfPCell.NO_BORDER;
                titleTable.AddCell(titleCell);

                var subtitleCell = CreateArabicCell("تقرير جرد المستودع ومستويات المخزون", titleFont, Element.ALIGN_CENTER);
                subtitleCell.Border = PdfPCell.NO_BORDER;
                titleTable.AddCell(subtitleCell);

                var dateCell = CreateArabicCell($"تاريخ وتوقيت الجرد: {DateTime.Now:yyyy-MM-dd HH:mm:ss}", GetArabicFont(11, Font.NORMAL, coffeeWarm), Element.ALIGN_CENTER);
                dateCell.Border = PdfPCell.NO_BORDER;
                titleTable.AddCell(dateCell);

                document.Add(titleTable);

                // Divider line
                var line = new Paragraph(new Chunk(new iTextSharp.text.pdf.draw.LineSeparator(1f, 100f, coffeeWarm, Element.ALIGN_CENTER, -5)));
                line.SpacingAfter = 15;
                document.Add(line);

                // Inventory Summary Cards
                var summaryTable = new PdfPTable(3);
                summaryTable.WidthPercentage = 100;
                summaryTable.SetWidths(new float[] { 1f, 1f, 1f });
                summaryTable.SpacingAfter = 20;
                summaryTable.RunDirection = PdfWriter.RUN_DIRECTION_RTL;

                summaryTable.AddCell(CreateArabicCell("إجمالي المواد المسجلة", boldFont, bg: coffeeCream));
                summaryTable.AddCell(CreateArabicCell("مواد منخفضة المخزون", boldFont, bg: coffeeCream));
                summaryTable.AddCell(CreateArabicCell("حالة المستودع العامة", boldFont, bg: coffeeCream));

                summaryTable.AddCell(CreateArabicCell(inventoryItems.Count.ToString(), boldFont));
                summaryTable.AddCell(CreateArabicCell(lowStockCount.ToString(), lowStockCount > 0 ? redBoldFont : boldFont, bg: lowStockCount > 0 ? alertBg : null));
                summaryTable.AddCell(CreateArabicCell(lowStockCount > 0 ? "⚠️ يحتاج شراء نواقص" : "✅ سليم ومستقر", lowStockCount > 0 ? redBoldFont : greenBoldFont));

                document.Add(summaryTable);

                // Detailed Inventory Table
                var inventoryTable = new PdfPTable(6);
                inventoryTable.WidthPercentage = 100;
                inventoryTable.SetWidths(new float[] { 0.5f, 1.8f, 1.1f, 0.8f, 1.1f, 1.1f });
                inventoryTable.SpacingAfter = 20;
                inventoryTable.RunDirection = PdfWriter.RUN_DIRECTION_RTL;

                inventoryTable.AddCell(CreateArabicCell("م", headerFont, bg: coffeeDeep));
                inventoryTable.AddCell(CreateArabicCell("المكون / المادة", headerFont, bg: coffeeDeep));
                inventoryTable.AddCell(CreateArabicCell("المخزون الحالي", headerFont, bg: coffeeDeep));
                inventoryTable.AddCell(CreateArabicCell("الوحدة", headerFont, bg: coffeeDeep));
                inventoryTable.AddCell(CreateArabicCell("حد التنبيه", headerFont, bg: coffeeDeep));
                inventoryTable.AddCell(CreateArabicCell("حالة المكون", headerFont, bg: coffeeDeep));

                int idx = 1;
                foreach (var item in inventoryItems)
                {
                    BaseColor? rowBg = (idx % 2 == 0) ? coffeeCream : white;
                    BaseColor? statusBg = rowBg;
                    Font statusFont = regularFont;
                    string statusText = "سليم ✅";

                    if (item.IsLowStock)
                    {
                        rowBg = alertBg;
                        statusBg = alertBg;
                        statusFont = redBoldFont;
                        statusText = "منخفض ⚠️";
                    }

                    inventoryTable.AddCell(CreateArabicCell(idx.ToString(), regularFont, bg: rowBg));
                    inventoryTable.AddCell(CreateArabicCell(item.NameAr, boldFont, Element.ALIGN_LEFT, bg: rowBg));
                    inventoryTable.AddCell(CreateArabicCell($"{item.StockLevel:F1}", item.IsLowStock ? redBoldFont : boldFont, bg: rowBg));
                    inventoryTable.AddCell(CreateArabicCell(GetUnitAr(item.Unit), regularFont, bg: rowBg));
                    inventoryTable.AddCell(CreateArabicCell($"{item.MinStockLevel:F1}", regularFont, bg: rowBg));
                    inventoryTable.AddCell(CreateArabicCell(statusText, statusFont, bg: statusBg));

                    idx++;
                }

                if (inventoryItems.Count == 0)
                {
                    inventoryTable.AddCell(CreateArabicCell("لا توجد مكونات مسجلة في المستودع حالياً", regularFont, colspan: 6));
                }

                document.Add(inventoryTable);

                // Footer
                var footerTable = new PdfPTable(1);
                footerTable.WidthPercentage = 100;
                footerTable.RunDirection = PdfWriter.RUN_DIRECTION_RTL;
                var footerCell = CreateArabicCell("تم جرد المخزن وطباعة المستند تلقائياً بواسطة نظام ROMA Cafe لإدارة المقاهي", GetArabicFont(9, Font.ITALIC, coffeeWarm), Element.ALIGN_CENTER);
                footerCell.Border = PdfPCell.NO_BORDER;
                footerTable.AddCell(footerCell);
                document.Add(footerTable);

                document.Close();
            }
        }

        private static string GetUnitAr(string? unit)
        {
            if (string.IsNullOrWhiteSpace(unit)) return string.Empty;
            switch (unit.ToLowerInvariant())
            {
                case "grams": return "جرام";
                case "ml": return "مل";
                case "pieces": return "حبة";
                default: return unit;
            }
        }

        // ----------------------------------------------------
        // XML Helper for Excel Escape Characters (strips illegal XML 1.0 control chars)
        // ----------------------------------------------------
        private static string EscapeXml(string? value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (c < 0x20 && c != '\t' && c != '\n' && c != '\r') continue;
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        // ----------------------------------------------------
        // 3. Export Sales Report to Excel (XML Spreadsheet)
        // ----------------------------------------------------
        public static void ExportSalesReportExcel(
            string filePath, 
            DateTime fromDate, 
            DateTime toDate, 
            double totalSales, 
            double totalDiscounts,
            double cashSales, 
            double cardSales, 
            int totalOrdersCount, 
            List<ItemSaleSummary> itemSales, 
            List<ShiftReportRow> shiftReports)
        {
            var sb = new StringBuilder();
            
            // Standard XML Spreadsheet 2003 Header
            sb.AppendLine("<?xml version=\"1.0\"?>");
            sb.AppendLine("<?mso-application mydata=\"Excel.Sheet\"?>");
            sb.AppendLine("<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\"");
            sb.AppendLine(" xmlns:o=\"urn:schemas-microsoft-com:office:office\"");
            sb.AppendLine(" xmlns:x=\"urn:schemas-microsoft-com:office:excel\"");
            sb.AppendLine(" xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\"");
            sb.AppendLine(" xmlns:html=\"http://www.w3.org/TR/REC-html40\">");
            
            // Styles definitions (Coffee shop colors)
            sb.AppendLine(" <Styles>");
            sb.AppendLine("  <Style ss:ID=\"Default\" ss:Name=\"Normal\">");
            sb.AppendLine("   <Alignment ss:Vertical=\"Center\"/>");
            sb.AppendLine("   <Borders/>");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Size=\"11\" ss:Color=\"#3F2305\"/>");
            sb.AppendLine("   <Interior/>");
            sb.AppendLine("   <NumberFormat/>");
            sb.AppendLine("   <Protection/>");
            sb.AppendLine("  </Style>");
            
            // Title style
            sb.AppendLine("  <Style ss:ID=\"TitleStyle\">");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Size=\"16\" ss:Color=\"#3F2305\"/>");
            sb.AppendLine("   <Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
            sb.AppendLine("  </Style>");
            
            // Header style
            sb.AppendLine("  <Style ss:ID=\"HeaderStyle\">");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Size=\"11\" ss:Color=\"#FFFFFF\"/>");
            sb.AppendLine("   <Interior ss:Color=\"#3F2305\" ss:Pattern=\"Solid\"/>");
            sb.AppendLine("   <Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
            sb.AppendLine("   <Borders>");
            sb.AppendLine("    <Border ss:Position=\"Bottom\" ss:LineStyle=\"Continuous\" ss:Weight=\"2\" ss:Color=\"#8C6239\"/>");
            sb.AppendLine("    <Border ss:Position=\"Left\" ss:LineStyle=\"Continuous\" ss:Weight=\"1\" ss:Color=\"#E3D5CA\"/>");
            sb.AppendLine("    <Border ss:Position=\"Right\" ss:LineStyle=\"Continuous\" ss:Weight=\"1\" ss:Color=\"#E3D5CA\"/>");
            sb.AppendLine("   </Borders>");
            sb.AppendLine("  </Style>");

            // Card title style
            sb.AppendLine("  <Style ss:ID=\"CardTitleStyle\">");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Size=\"11\" ss:Color=\"#3F2305\"/>");
            sb.AppendLine("   <Interior ss:Color=\"#F5EBE0\" ss:Pattern=\"Solid\"/>");
            sb.AppendLine("   <Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
            sb.AppendLine("   <Borders>");
            sb.AppendLine("    <Border ss:Position=\"Bottom\" ss:LineStyle=\"Continuous\" ss:Weight=\"1\" ss:Color=\"#E3D5CA\"/>");
            sb.AppendLine("   </Borders>");
            sb.AppendLine("  </Style>");

            // Card Value style
            sb.AppendLine("  <Style ss:ID=\"CardValueStyle\">");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Size=\"13\" ss:Color=\"#8C6239\"/>");
            sb.AppendLine("   <Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
            sb.AppendLine("  </Style>");

            // Alternating Row style
            sb.AppendLine("  <Style ss:ID=\"AltRowStyle\">");
            sb.AppendLine("   <Interior ss:Color=\"#F5EBE0\" ss:Pattern=\"Solid\"/>");
            sb.AppendLine("   <Borders>");
            sb.AppendLine("    <Border ss:Position=\"Bottom\" ss:LineStyle=\"Continuous\" ss:Weight=\"1\" ss:Color=\"#E3D5CA\"/>");
            sb.AppendLine("   </Borders>");
            sb.AppendLine("  </Style>");

            // Alert Red row
            sb.AppendLine("  <Style ss:ID=\"RedRowStyle\">");
            sb.AppendLine("   <Interior ss:Color=\"#FDE2E4\" ss:Pattern=\"Solid\"/>");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Color=\"#A4161A\"/>");
            sb.AppendLine("   <Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
            sb.AppendLine("  </Style>");

            // Normal bold style
            sb.AppendLine("  <Style ss:ID=\"BoldStyle\">");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Color=\"#3F2305\"/>");
            sb.AppendLine("  </Style>");
            
            sb.AppendLine(" </Styles>");

            // ==========================================
            // SHEET 1: Summary (الملخص العام)
            // ==========================================
            sb.AppendLine(" <Worksheet ss:Name=\"الملخص العام والموظفين\">");
            sb.AppendLine("  <Table ss:DefaultRowHeight=\"24\">");
            sb.AppendLine("   <Column ss:Width=\"180\"/>");
            sb.AppendLine("   <Column ss:Width=\"110\"/>");
            sb.AppendLine("   <Column ss:Width=\"110\"/>");
            sb.AppendLine("   <Column ss:Width=\"110\"/>");
            sb.AppendLine("   <Column ss:Width=\"110\"/>");
            sb.AppendLine("   <Column ss:Width=\"140\"/>");
            
            // Row 1: Title
            sb.AppendLine("   <Row ss:Height=\"32\">");
            sb.AppendLine("    <Cell ss:MergeAcross=\"5\" ss:StyleID=\"TitleStyle\"><Data ss:Type=\"String\">☕ ROMA Cafe - ملخص مبيعات وجرد الموظفين</Data></Cell>");
            sb.AppendLine("   </Row>");
            
            // Row 2: Subtitle/Date
            sb.AppendLine("   <Row ss:Height=\"20\">");
            sb.AppendLine("    <Cell ss:MergeAcross=\"5\"><Data ss:Type=\"String\">" + $"الفترة: من {fromDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)} إلى {toDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)} | تاريخ التصدير: {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}" + "</Data></Cell>");
            sb.AppendLine("   </Row>");
            sb.AppendLine("   <Row ss:Height=\"15\"></Row>"); // Empty spacer

            double debtSales = Math.Max(0, Math.Round(totalSales - cashSales - cardSales, 2));

            // Row 4: Key-Value Summary Block
            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell ss:StyleID=\"BoldStyle\"><Data ss:Type=\"String\">📊 ملخص عام للفترة:</Data></Cell>");
            sb.AppendLine("   </Row>");
            
            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell ss:StyleID=\"AltRowStyle\"><Data ss:Type=\"String\">إجمالي المبيعات (الصافي):</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"CardValueStyle\"><Data ss:Type=\"Number\">" + InvNum(totalSales) + "</Data></Cell>");
            sb.AppendLine("   </Row>");

            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell><Data ss:Type=\"String\">إجمالي الخصومات الممنوحة:</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"CardValueStyle\"><Data ss:Type=\"Number\">" + InvNum(totalDiscounts) + "</Data></Cell>");
            sb.AppendLine("   </Row>");

            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell ss:StyleID=\"AltRowStyle\"><Data ss:Type=\"String\">مبيعات كاش (النقدي):</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"CardValueStyle\"><Data ss:Type=\"Number\">" + InvNum(cashSales) + "</Data></Cell>");
            sb.AppendLine("   </Row>");

            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell><Data ss:Type=\"String\">مبيعات بطاقة:</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"CardValueStyle\"><Data ss:Type=\"Number\">" + InvNum(cardSales) + "</Data></Cell>");
            sb.AppendLine("   </Row>");

            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell ss:StyleID=\"AltRowStyle\"><Data ss:Type=\"String\">مبيعات ذمم / دين:</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"CardValueStyle\"><Data ss:Type=\"Number\">" + InvNum(debtSales) + "</Data></Cell>");
            sb.AppendLine("   </Row>");

            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell><Data ss:Type=\"String\">عدد الطلبات المنجزة:</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"BoldStyle\"><Data ss:Type=\"Number\">" + totalOrdersCount + "</Data></Cell>");
            sb.AppendLine("   </Row>");
            sb.AppendLine("   <Row ss:Height=\"15\"></Row>"); // Spacer

            // Row 7: Cashier Stats Table Title
            sb.AppendLine("   <Row ss:Height=\"24\">");
            sb.AppendLine("    <Cell ss:MergeAcross=\"5\" ss:StyleID=\"BoldStyle\"><Data ss:Type=\"String\">📊 مبيعات وحسابات الموظفين خلال الفترة:</Data></Cell>");
            sb.AppendLine("   </Row>");

            // Row 8: Table Header
            sb.AppendLine("   <Row ss:Height=\"26\">");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">الموظف (الكاشير)</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">الورديات</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">مبيعات كاش</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">مبيعات بطاقة</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">المصاريف</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">عجز / زيادة</Data></Cell>");
            sb.AppendLine("   </Row>");

            // Row 9+: Data Rows (Group by CashierId for accuracy)
            var cashierGroup = shiftReports
                .GroupBy(s => s.CashierId)
                .Select(g => new
                {
                    CashierName = g.First().CashierName,
                    ShiftsCount = g.Count(),
                    TotalCashSales = g.Sum(s => s.CashSales),
                    TotalCardSales = g.Sum(s => s.CardSales),
                    TotalExpenses = g.Sum(s => s.TotalExpenses),
                    TotalDiscrepancy = g.Sum(s => s.Discrepancy ?? 0.0)
                }).ToList();

            foreach (var cashr in cashierGroup)
            {
                string rowStyle = "";
                if (cashr.TotalDiscrepancy < -0.01) rowStyle = " ss:StyleID=\"RedRowStyle\"";

                sb.AppendLine("   <Row>");
                sb.AppendLine("    <Cell ss:StyleID=\"BoldStyle\"><Data ss:Type=\"String\">" + EscapeXml(cashr.CashierName) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + cashr.ShiftsCount + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(cashr.TotalCashSales) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(cashr.TotalCardSales) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(cashr.TotalExpenses) + "</Data></Cell>");
                
                string discVal = cashr.TotalDiscrepancy.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                if (cashr.TotalDiscrepancy < -0.01) discVal = $"-{Math.Abs(cashr.TotalDiscrepancy).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)} (عجز)";
                else if (cashr.TotalDiscrepancy > 0.01) discVal = $"+{cashr.TotalDiscrepancy.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)} (زيادة)";
                else discVal = "0.00 (سليم)";
                
                sb.AppendLine("    <Cell" + rowStyle + "><Data ss:Type=\"String\">" + EscapeXml(discVal) + "</Data></Cell>");
                sb.AppendLine("   </Row>");
            }

            if (cashierGroup.Count == 0)
            {
                sb.AppendLine("   <Row>");
                sb.AppendLine("    <Cell ss:MergeAcross=\"5\"><Data ss:Type=\"String\">لا توجد سجلات مبيعات موظفين في هذه الفترة</Data></Cell>");
                sb.AppendLine("   </Row>");
            }

            sb.AppendLine("  </Table>");
            sb.AppendLine(" </Worksheet>");

            // ==========================================
            // SHEET 2: Product Sales (تحليل المنتجات)
            // ==========================================
            sb.AppendLine(" <Worksheet ss:Name=\"تحليل مبيعات المنتجات\">");
            sb.AppendLine("  <Table ss:DefaultRowHeight=\"24\">");
            sb.AppendLine("   <Column ss:Width=\"50\"/>");
            sb.AppendLine("   <Column ss:Width=\"220\"/>");
            sb.AppendLine("   <Column ss:Width=\"140\"/>");
            sb.AppendLine("   <Column ss:Width=\"160\"/>");

            // Row 1: Header
            sb.AppendLine("   <Row ss:Height=\"30\">");
            sb.AppendLine("    <Cell ss:MergeAcross=\"3\" ss:StyleID=\"TitleStyle\"><Data ss:Type=\"String\">📈 تحليل المنتجات والمبيعات</Data></Cell>");
            sb.AppendLine("   </Row>");
            sb.AppendLine("   <Row ss:Height=\"15\"></Row>"); // Spacer

            sb.AppendLine("   <Row ss:Height=\"26\">");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">م</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">اسم المنتج</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">الكمية المباعة</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">إجمالي إيرادات المبيعات</Data></Cell>");
            sb.AppendLine("   </Row>");

            int pIdx = 1;
            foreach (var item in itemSales)
            {
                string altStyle = (pIdx % 2 == 0) ? " ss:StyleID=\"AltRowStyle\"" : "";
                sb.AppendLine("   <Row" + altStyle + ">");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + pIdx + "</Data></Cell>");
                sb.AppendLine("    <Cell ss:StyleID=\"BoldStyle\"><Data ss:Type=\"String\">" + EscapeXml(item.ProductNameAr) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + item.QuantitySold + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(item.TotalRevenue) + "</Data></Cell>");
                sb.AppendLine("   </Row>");
                pIdx++;
            }

            if (itemSales.Count == 0)
            {
                sb.AppendLine("   <Row>");
                sb.AppendLine("    <Cell ss:MergeAcross=\"3\"><Data ss:Type=\"String\">لا توجد مبيعات منتجات مسجلة</Data></Cell>");
                sb.AppendLine("   </Row>");
            }

            sb.AppendLine("  </Table>");
            sb.AppendLine(" </Worksheet>");

            // ==========================================
            // SHEET 3: Shift Log (سجل الورديات)
            // ==========================================
            sb.AppendLine(" <Worksheet ss:Name=\"سجل الورديات التفصيلي\">");
            sb.AppendLine("  <Table ss:DefaultRowHeight=\"24\">");
            sb.AppendLine("   <Column ss:Width=\"140\"/>"); // Cashier
            sb.AppendLine("   <Column ss:Width=\"100\"/>"); // Status
            sb.AppendLine("   <Column ss:Width=\"130\"/>"); // Start
            sb.AppendLine("   <Column ss:Width=\"100\"/>"); // Starting cash
            sb.AppendLine("   <Column ss:Width=\"90\"/>");  // Cash sales
            sb.AppendLine("   <Column ss:Width=\"90\"/>");  // Card sales
            sb.AppendLine("   <Column ss:Width=\"95\"/>");  // Debt cash repayments
            sb.AppendLine("   <Column ss:Width=\"90\"/>");  // Expenses
            sb.AppendLine("   <Column ss:Width=\"110\"/>"); // Expected
            sb.AppendLine("   <Column ss:Width=\"110\"/>"); // Actual
            sb.AppendLine("   <Column ss:Width=\"110\"/>"); // Discrepancy

            sb.AppendLine("   <Row ss:Height=\"28\">");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">الموظف</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">الحالة</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">البداية</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">البداية كاش</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">مبيعات كاش</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">مبيعات بطاقة</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">تحصيل ذمم كاش</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">المصاريف</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">المتوقع بالصندوق</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">الفعلي بالصندوق</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">الفارق</Data></Cell>");
            sb.AppendLine("   </Row>");

            foreach (var s in shiftReports)
            {
                string rowStyle = "";
                if (s.IsDiscrepancyNegative) rowStyle = " ss:StyleID=\"RedRowStyle\"";

                sb.AppendLine("   <Row>");
                sb.AppendLine("    <Cell ss:StyleID=\"BoldStyle\"><Data ss:Type=\"String\">" + EscapeXml(s.CashierName) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"String\">" + (s.Status == "Open" ? "مفتوحة" : "مغلقة") + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"String\">" + s.StartTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(s.StartingCash) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(s.CashSales) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(s.CardSales) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(s.DebtCashPayments) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(s.TotalExpenses) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(s.ExpectedEndingCash) + "</Data></Cell>");
                
                if (s.EndingCash.HasValue)
                    sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(s.EndingCash.Value) + "</Data></Cell>");
                else
                    sb.AppendLine("    <Cell><Data ss:Type=\"String\">قيد العمل</Data></Cell>");

                if (s.Discrepancy.HasValue)
                    sb.AppendLine("    <Cell" + rowStyle + "><Data ss:Type=\"Number\">" + InvNum(s.Discrepancy.Value) + "</Data></Cell>");
                else
                    sb.AppendLine("    <Cell><Data ss:Type=\"String\">-</Data></Cell>");

                sb.AppendLine("   </Row>");
            }

            sb.AppendLine("  </Table>");
            sb.AppendLine(" </Worksheet>");

            sb.AppendLine("</Workbook>");
            
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        }

        // ----------------------------------------------------
        // 4. Export Inventory Report to Excel (XML Spreadsheet)
        // ----------------------------------------------------
        public static void ExportInventoryReportExcel(string filePath, List<InventoryItem> inventoryItems)
        {
            var sb = new StringBuilder();
            
            sb.AppendLine("<?xml version=\"1.0\"?>");
            sb.AppendLine("<?mso-application mydata=\"Excel.Sheet\"?>");
            sb.AppendLine("<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\"");
            sb.AppendLine(" xmlns:o=\"urn:schemas-microsoft-com:office:office\"");
            sb.AppendLine(" xmlns:x=\"urn:schemas-microsoft-com:office:excel\"");
            sb.AppendLine(" xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\"");
            sb.AppendLine(" xmlns:html=\"http://www.w3.org/TR/REC-html40\">");
            
            // Styles definitions
            sb.AppendLine(" <Styles>");
            sb.AppendLine("  <Style ss:ID=\"Default\" ss:Name=\"Normal\">");
            sb.AppendLine("   <Alignment ss:Vertical=\"Center\"/>");
            sb.AppendLine("   <Borders/>");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Size=\"11\" ss:Color=\"#3F2305\"/>");
            sb.AppendLine("  </Style>");
            
            sb.AppendLine("  <Style ss:ID=\"TitleStyle\">");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Size=\"16\" ss:Color=\"#3F2305\"/>");
            sb.AppendLine("   <Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
            sb.AppendLine("  </Style>");
            
            sb.AppendLine("  <Style ss:ID=\"HeaderStyle\">");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Size=\"11\" ss:Color=\"#FFFFFF\"/>");
            sb.AppendLine("   <Interior ss:Color=\"#3F2305\" ss:Pattern=\"Solid\"/>");
            sb.AppendLine("   <Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
            sb.AppendLine("   <Borders>");
            sb.AppendLine("    <Border ss:Position=\"Bottom\" ss:LineStyle=\"Continuous\" ss:Weight=\"2\" ss:Color=\"#8C6239\"/>");
            sb.AppendLine("    <Border ss:Position=\"Left\" ss:LineStyle=\"Continuous\" ss:Weight=\"1\" ss:Color=\"#E3D5CA\"/>");
            sb.AppendLine("    <Border ss:Position=\"Right\" ss:LineStyle=\"Continuous\" ss:Weight=\"1\" ss:Color=\"#E3D5CA\"/>");
            sb.AppendLine("   </Borders>");
            sb.AppendLine("  </Style>");

            sb.AppendLine("  <Style ss:ID=\"CardTitleStyle\">");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Size=\"11\" ss:Color=\"#3F2305\"/>");
            sb.AppendLine("   <Interior ss:Color=\"#F5EBE0\" ss:Pattern=\"Solid\"/>");
            sb.AppendLine("   <Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
            sb.AppendLine("  </Style>");

            sb.AppendLine("  <Style ss:ID=\"CardValueStyle\">");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Size=\"13\" ss:Color=\"#8C6239\"/>");
            sb.AppendLine("   <Alignment ss:Horizontal=\"Center\" ss:Vertical=\"Center\"/>");
            sb.AppendLine("  </Style>");

            sb.AppendLine("  <Style ss:ID=\"AltRowStyle\">");
            sb.AppendLine("   <Interior ss:Color=\"#F5EBE0\" ss:Pattern=\"Solid\"/>");
            sb.AppendLine("  </Style>");

            sb.AppendLine("  <Style ss:ID=\"RedRowStyle\">");
            sb.AppendLine("   <Interior ss:Color=\"#FDE2E4\" ss:Pattern=\"Solid\"/>");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Color=\"#A4161A\"/>");
            sb.AppendLine("  </Style>");

            sb.AppendLine("  <Style ss:ID=\"BoldStyle\">");
            sb.AppendLine("   <Font ss:FontName=\"Segoe UI\" ss:Bold=\"1\" ss:Color=\"#3F2305\"/>");
            sb.AppendLine("  </Style>");
            sb.AppendLine(" </Styles>");

            // Worksheet
            sb.AppendLine(" <Worksheet ss:Name=\"جرد المخزون\">");
            sb.AppendLine("  <Table ss:DefaultRowHeight=\"24\">");
            sb.AppendLine("   <Column ss:Width=\"50\"/>");
            sb.AppendLine("   <Column ss:Width=\"200\"/>");
            sb.AppendLine("   <Column ss:Width=\"120\"/>");
            sb.AppendLine("   <Column ss:Width=\"100\"/>");
            sb.AppendLine("   <Column ss:Width=\"120\"/>");
            sb.AppendLine("   <Column ss:Width=\"120\"/>");

            // Row 1: Title
            sb.AppendLine("   <Row ss:Height=\"32\">");
            sb.AppendLine("    <Cell ss:MergeAcross=\"5\" ss:StyleID=\"TitleStyle\"><Data ss:Type=\"String\">🌾 ROMA Cafe - تقرير جرد المخزون والكميات</Data></Cell>");
            sb.AppendLine("   </Row>");
            
            // Row 2: Date
            sb.AppendLine("   <Row ss:Height=\"20\">");
            sb.AppendLine("    <Cell ss:MergeAcross=\"5\"><Data ss:Type=\"String\">" + $"تاريخ وتوقيت جرد المستودع: {DateTime.Now:yyyy-MM-dd HH:mm:ss}" + "</Data></Cell>");
            sb.AppendLine("   </Row>");
            sb.AppendLine("   <Row ss:Height=\"15\"></Row>"); // Spacer

            int lowStockCount = inventoryItems.Count(item => item.IsLowStock);

            // Row 4: Key-Value Summary Block
            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell ss:StyleID=\"BoldStyle\"><Data ss:Type=\"String\">📊 ملخص حالة المستودع:</Data></Cell>");
            sb.AppendLine("   </Row>");
            
            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell ss:StyleID=\"AltRowStyle\"><Data ss:Type=\"String\">إجمالي المواد المسجلة:</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"BoldStyle\"><Data ss:Type=\"Number\">" + inventoryItems.Count + "</Data></Cell>");
            sb.AppendLine("   </Row>");

            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell><Data ss:Type=\"String\">مواد منخفضة المخزون:</Data></Cell>");
            string lowStockStyle = lowStockCount > 0 ? " ss:StyleID=\"RedRowStyle\"" : "";
            sb.AppendLine("    <Cell" + lowStockStyle + "><Data ss:Type=\"Number\">" + lowStockCount + "</Data></Cell>");
            sb.AppendLine("   </Row>");

            sb.AppendLine("   <Row>");
            sb.AppendLine("    <Cell ss:StyleID=\"AltRowStyle\"><Data ss:Type=\"String\">حالة المستودع العامة:</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"BoldStyle\"><Data ss:Type=\"String\">" + (lowStockCount > 0 ? "⚠️ يحتاج شراء نواقص" : "✅ سليم ومستقر") + "</Data></Cell>");
            sb.AppendLine("   </Row>");
            sb.AppendLine("   <Row ss:Height=\"15\"></Row>"); // Spacer

            // Table Header
            sb.AppendLine("   <Row ss:Height=\"26\">");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">م</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">المادة / المكون</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">المخزون الحالي</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">الوحدة</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">الحد الأدنى للتنبيه</Data></Cell>");
            sb.AppendLine("    <Cell ss:StyleID=\"HeaderStyle\"><Data ss:Type=\"String\">حالة الكمية</Data></Cell>");
            sb.AppendLine("   </Row>");

            int idx = 1;
            foreach (var item in inventoryItems)
            {
                string rowStyle = "";
                string status = "سليم ✅";
                if (item.IsLowStock)
                {
                    rowStyle = " ss:StyleID=\"RedRowStyle\"";
                    status = "منخفض المخزن ⚠️";
                }
                else if (idx % 2 == 0)
                {
                    rowStyle = " ss:StyleID=\"AltRowStyle\"";
                }

                sb.AppendLine("   <Row" + rowStyle + ">");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + idx + "</Data></Cell>");
                sb.AppendLine("    <Cell ss:StyleID=\"BoldStyle\"><Data ss:Type=\"String\">" + EscapeXml(item.NameAr) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(item.StockLevel) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"String\">" + EscapeXml(GetUnitAr(item.Unit ?? "")) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"Number\">" + InvNum(item.MinStockLevel) + "</Data></Cell>");
                sb.AppendLine("    <Cell><Data ss:Type=\"String\">" + EscapeXml(status) + "</Data></Cell>");
                sb.AppendLine("   </Row>");
                idx++;
            }

            if (inventoryItems.Count == 0)
            {
                sb.AppendLine("   <Row>");
                sb.AppendLine("    <Cell ss:MergeAcross=\"5\"><Data ss:Type=\"String\">لا توجد مواد مسجلة</Data></Cell>");
                sb.AppendLine("   </Row>");
            }

            sb.AppendLine("  </Table>");
            sb.AppendLine(" </Worksheet>");
            sb.AppendLine("</Workbook>");

            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        }
    }
}
