using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using DoubleShoter.ViewModels;

namespace DoubleShoter.Helpers
{
    public class PrinterHelper
    {
        // Structure and API declarations for raw printing using Unicode (LPWStr):
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public class DOCINFOW
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string pDocName = "ROMA Cafe Receipt";
            [MarshalAs(UnmanagedType.LPWStr)] public string? pOutputFile = null;
            [MarshalAs(UnmanagedType.LPWStr)] public string pDataType = "RAW";
        }

        [DllImport("winspool.Drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool OpenPrinter([MarshalAs(UnmanagedType.LPWStr)] string szPrinter, out IntPtr hPrinter, IntPtr pd);

        [DllImport("winspool.Drv", EntryPoint = "ClosePrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool ClosePrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool StartDocPrinter(IntPtr hPrinter, int level, [In, MarshalAs(UnmanagedType.LPStruct)] DOCINFOW di);

        [DllImport("winspool.Drv", EntryPoint = "EndDocPrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool EndDocPrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "StartPagePrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool StartPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "EndPagePrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool EndPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.Drv", EntryPoint = "WritePrinter", SetLastError = true, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
        public static extern bool WritePrinter(IntPtr hPrinter, IntPtr pBytes, int dwCount, out int dwWritten);

        /// <summary>
        /// Reliably gets all installed printers on the system (Local, Network, Shared, USB, Bluetooth, Virtual)
        /// with full support for Arabic, English, and network paths.
        /// </summary>
        public static List<string> GetInstalledPrinters()
        {
            var printerSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Query via GDI+ PrinterSettings (covers all local, network, USB, and virtual printers)
            try
            {
                foreach (string p in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
                {
                    if (!string.IsNullOrWhiteSpace(p))
                        printerSet.Add(p.Trim());
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error querying PrinterSettings.InstalledPrinters: {ex.Message}");
            }

            // 2. Query via WPF LocalPrintServer (properly dispose PrintQueueCollection & each PrintQueue!)
            try
            {
                using var printServer = new System.Printing.LocalPrintServer();
                using var queues = printServer.GetPrintQueues(new[]
                {
                    System.Printing.EnumeratedPrintQueueTypes.Local,
                    System.Printing.EnumeratedPrintQueueTypes.Connections,
                    System.Printing.EnumeratedPrintQueueTypes.Shared
                });
                foreach (var queue in queues)
                {
                    using (queue)
                    {
                        if (!string.IsNullOrWhiteSpace(queue.FullName))
                            printerSet.Add(queue.FullName.Trim());
                        else if (!string.IsNullOrWhiteSpace(queue.Name))
                            printerSet.Add(queue.Name.Trim());
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error querying LocalPrintServer: {ex.Message}");
            }

            // 3. Query via Windows Registry Devices list
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Devices");
                if (key != null)
                {
                    foreach (var valName in key.GetValueNames())
                    {
                        if (!string.IsNullOrWhiteSpace(valName))
                            printerSet.Add(valName.Trim());
                    }
                }
            }
            catch { }

            return printerSet.OrderBy(p => p).ToList();
        }

        private static readonly string[] VirtualPrinterKeywords =
        {
            "Microsoft Print to PDF",
            "Microsoft XPS Document Writer",
            "OneNote",
            "Adobe PDF",
            "Foxit",
            "CutePDF",
            "PDFCreator",
            "Nitro PDF",
            "Bullzip PDF",
            "doPDF",
            "PrimoPDF",
            "PDF24",
            "WPS PDF",
            "AnyDesk Printer",
            "TeamViewer",
            "Snagit",
            "WebEx Document Loader"
        };

        /// <summary>
        /// Returns true if the Windows printer is a virtual/document printer (PDF, XPS, Fax, OneNote, etc.)
        /// that would pop up a Save File dialog instead of printing to a physical receipt printer.
        /// </summary>
        public static bool IsVirtualPrinter(string? printerName)
        {
            if (string.IsNullOrWhiteSpace(printerName)) return true;
            string name = printerName.Trim();

            if (name.Equals("Fax", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Microsoft Fax", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(" Fax", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (var keyword in VirtualPrinterKeywords)
            {
                if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Pure resolver returning all physically connected printers (configured POS printers first,
        /// followed by every other installed physical printer), deduplicated and excluding virtual or offline printers.
        /// </summary>
        public static List<string> ResolveConnectedPhysicalPrinters(
            IEnumerable<string?> configuredPrinters,
            IEnumerable<string?> installedPrinters,
            IEnumerable<string?>? offlinePrinters = null)
        {
            var installedList = (installedPrinters ?? Array.Empty<string?>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var installedSet = new HashSet<string>(installedList, StringComparer.OrdinalIgnoreCase);
            var offlineSet = new HashSet<string>(
                (offlinePrinters ?? Array.Empty<string?>())
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => p!.Trim()),
                StringComparer.OrdinalIgnoreCase);

            var resolved = new List<string>();
            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Prioritise configured POS printers (Cashier, Kitchen, Bar) if installed & online
            foreach (var raw in configuredPrinters ?? Array.Empty<string?>())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string name = raw.Trim();
                if (IsVirtualPrinter(name)) continue;
                if (installedSet.Count > 0 && !installedSet.Contains(name)) continue;
                if (offlineSet.Contains(name)) continue;

                if (added.Add(name))
                {
                    resolved.Add(name);
                }
            }

            // 2. Include every other physically installed & online Windows printer
            foreach (var name in installedList)
            {
                if (IsVirtualPrinter(name)) continue;
                if (offlineSet.Contains(name)) continue;

                if (added.Add(name))
                {
                    resolved.Add(name);
                }
            }

            return resolved;
        }

        /// <summary>
        /// Queries Windows ONCE for all currently connected/online physical printers (configured + plugged-in).
        /// </summary>
        public static List<string> GetConnectedPhysicalPrinters()
        {
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var offline = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using var printServer = new System.Printing.LocalPrintServer();
                using var queues = printServer.GetPrintQueues(new[]
                {
                    System.Printing.EnumeratedPrintQueueTypes.Local,
                    System.Printing.EnumeratedPrintQueueTypes.Connections,
                    System.Printing.EnumeratedPrintQueueTypes.Shared
                });
                foreach (var queue in queues)
                {
                    using (queue)
                    {
                        try
                        {
                            string name = !string.IsNullOrWhiteSpace(queue.FullName) ? queue.FullName.Trim() : (queue.Name?.Trim() ?? string.Empty);
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            installed.Add(name);

                            bool isOffline = queue.IsOffline ||
                                             (queue.QueueStatus & System.Printing.PrintQueueStatus.Offline) != 0;
                            if (isOffline)
                            {
                                offline.Add(name);
                                if (!string.IsNullOrWhiteSpace(queue.Name)) offline.Add(queue.Name.Trim());
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error enumerating print queues: {ex.Message}");
            }

            if (installed.Count == 0)
            {
                foreach (var p in GetInstalledPrinters()) installed.Add(p);
            }

            var configured = new[]
            {
                SettingsHelper.Current.PrinterName,
                SettingsHelper.Current.KitchenPrinterName,
                SettingsHelper.Current.BarPrinterName
            };

            return ResolveConnectedPhysicalPrinters(configured, installed, offline);
        }

        private static bool IsPrimaryCashierPrinter(string printerName, IReadOnlyList<string> allTargets)
        {
            string configuredCashier = SettingsHelper.Current.PrinterName?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(configuredCashier))
                return string.Equals(printerName.Trim(), configuredCashier, StringComparison.OrdinalIgnoreCase);
            return allTargets.Count > 0 && string.Equals(printerName.Trim(), allTargets[0].Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static byte[] RenderVisualToEscPosBytes(FrameworkElement element, bool openCashDrawer)
        {
            double width = element.ActualWidth;
            if (width <= 0 || double.IsNaN(width)) width = element.Width;
            if (width <= 0 || double.IsNaN(width)) width = SettingsHelper.Current.ReceiptPaperWidth > 150 ? SettingsHelper.Current.ReceiptPaperWidth : 520;

            double height = element.ActualHeight;
            if (height <= 0 || double.IsNaN(height))
            {
                element.Measure(new Size(width, double.PositiveInfinity));
                height = element.DesiredSize.Height;
                element.Arrange(new Rect(0, 0, width, height));
                element.UpdateLayout();
            }
            else
            {
                element.Measure(new Size(width, double.PositiveInfinity));
                double desiredHeight = element.DesiredSize.Height;
                if (desiredHeight > 0 && Math.Abs(desiredHeight - height) > 1.0)
                {
                    height = desiredHeight;
                    element.Arrange(new Rect(0, 0, width, height));
                    element.UpdateLayout();
                }
            }
            if (height <= 0 || double.IsNaN(height)) height = 600;

            int finalWidth = (int)Math.Ceiling(width);
            int finalHeight = (int)Math.Ceiling(height);

            RenderTargetBitmap elementRender = new RenderTargetBitmap(finalWidth, finalHeight, 96, 96, PixelFormats.Pbgra32);
            elementRender.Render(element);

            RenderTargetBitmap renderTarget = new RenderTargetBitmap(finalWidth, finalHeight, 96, 96, PixelFormats.Pbgra32);
            DrawingVisual visual = new DrawingVisual();
            using (DrawingContext context = visual.RenderOpen())
            {
                context.DrawRectangle(Brushes.White, null, new Rect(0, 0, finalWidth, finalHeight));
                if (element.FlowDirection == FlowDirection.RightToLeft && element.IsLoaded)
                {
                    context.PushTransform(new ScaleTransform(-1, 1, finalWidth / 2.0, finalHeight / 2.0));
                    context.DrawImage(elementRender, new Rect(0, 0, finalWidth, finalHeight));
                    context.Pop();
                }
                else
                {
                    context.DrawImage(elementRender, new Rect(0, 0, finalWidth, finalHeight));
                }
            }
            renderTarget.Render(visual);

            int darkness = ResolveDarknessThreshold(SettingsHelper.Current.ReceiptPrintDarkness);
            return ConvertBitmapToEscPos(renderTarget, darkness, openCashDrawer);
        }

        public static bool OpenCashDrawer(string printerName)
        {
            if (string.IsNullOrWhiteSpace(printerName)) return false;
            byte[] pulse = new byte[] { 0x1B, 0x70, 0x00, 0x19, 0xFA };
            return SendBytesToPrinter(printerName, pulse);
        }

        public sealed record MultiPrintResult(
            int SucceededCount,
            int TotalAttempted,
            IReadOnlyList<string> SucceededPrinters,
            IReadOnlyList<string> FailedPrinters);

        /// <summary>
        /// Prints a receipt immediately to ALL connected physical printers without displaying any preview dialog.
        /// </summary>
        public static MultiPrintResult PrintReceiptToAllConnectedPrinters(
            int tableNumber,
            int orderId,
            string cashierOrWaiterName,
            IEnumerable<POSOrderItem> items,
            double total,
            double discount = 0,
            string orderNotes = "",
            string headerBadge = "",
            bool openCashDrawer = false)
        {
            var targets = GetConnectedPhysicalPrinters();
            if (targets.Count == 0)
            {
                return new MultiPrintResult(0, 0, Array.Empty<string>(), Array.Empty<string>());
            }

            var succeeded = new List<string>();
            var failed = new List<string>();

            try
            {
                var visual = BuildReceiptVisual(tableNumber, orderId, cashierOrWaiterName, items, total, discount, orderNotes, headerBadge);
                if (SettingsHelper.Current.UseDirectPrinting)
                {
                    // Render ESC/POS bytes ONCE (instead of 2 RenderTargetBitmaps per printer!)
                    byte[] baseBytes = RenderVisualToEscPosBytes(visual, openCashDrawer: false);
                    byte[]? drawerBytes = openCashDrawer ? RenderVisualToEscPosBytes(visual, openCashDrawer: true) : null;
                    var printTasks = targets.Select(printer =>
                    {
                        bool kickDrawer = openCashDrawer && IsPrimaryCashierPrinter(printer, targets);
                        byte[] bytesToSend = (kickDrawer && drawerBytes != null) ? drawerBytes : baseBytes;
                        return System.Threading.Tasks.Task.Run(() =>
                        {
                            bool rawOk = SendBytesToPrinter(printer, bytesToSend);
                            return (printer, rawOk, kickDrawer);
                        });
                    }).ToArray();

                    System.Threading.Tasks.Task.WaitAll(printTasks);
                    foreach (var t in printTasks)
                    {
                        var (printer, rawOk, kickDrawer) = t.Result;
                        if (rawOk)
                        {
                            succeeded.Add(printer);
                        }
                        else
                        {
                            bool fallbackOk = PrintViaWpfQueue(visual, printer, $"ROMA Cafe Table {tableNumber} Order #{orderId}", kickDrawer);
                            if (fallbackOk) succeeded.Add(printer);
                            else failed.Add(printer);
                        }
                    }
                }
                else
                {
                    foreach (var printer in targets)
                    {
                        try
                        {
                            bool kickDrawer = openCashDrawer && IsPrimaryCashierPrinter(printer, targets);
                            bool ok = PrintViaWpfQueue(visual, printer, $"ROMA Cafe Table {tableNumber} Order #{orderId}", kickDrawer);
                            if (ok) succeeded.Add(printer);
                            else failed.Add(printer);
                        }
                        catch (Exception ex)
                        {
                            failed.Add(printer);
                            System.Diagnostics.Debug.WriteLine($"Error printing to '{printer}': {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error building receipt visual for multi-print: {ex.Message}");
                foreach (var p in targets)
                {
                    if (!succeeded.Contains(p) && !failed.Contains(p)) failed.Add(p);
                }
            }

            return new MultiPrintResult(succeeded.Count, targets.Count, succeeded, failed);
        }

        public static bool SendBytesToPrinter(string szPrinterName, byte[] bytes)
        {
            if (string.IsNullOrWhiteSpace(szPrinterName) || bytes == null || bytes.Length == 0) return false;

            IntPtr pUnmanagedBytes = Marshal.AllocCoTaskMem(bytes.Length);
            Marshal.Copy(bytes, 0, pUnmanagedBytes, bytes.Length);
            
            bool bSuccess = false;
            IntPtr hPrinter = IntPtr.Zero;
            DOCINFOW di = new DOCINFOW();

            try
            {
                if (OpenPrinter(szPrinterName.Trim(), out hPrinter, IntPtr.Zero))
                {
                    try
                    {
                        if (StartDocPrinter(hPrinter, 1, di))
                        {
                            try
                            {
                                if (StartPagePrinter(hPrinter))
                                {
                                    try
                                    {
                                        int totalWritten = 0;
                                        bSuccess = true;
                                        while (totalWritten < bytes.Length)
                                        {
                                            IntPtr slicePtr = IntPtr.Add(pUnmanagedBytes, totalWritten);
                                            int remaining = bytes.Length - totalWritten;
                                            if (!WritePrinter(hPrinter, slicePtr, remaining, out int dwWritten) || dwWritten <= 0)
                                            {
                                                bSuccess = false;
                                                break;
                                            }
                                            totalWritten += dwWritten;
                                        }
                                    }
                                    finally
                                    {
                                        EndPagePrinter(hPrinter);
                                    }
                                }
                            }
                            finally
                            {
                                EndDocPrinter(hPrinter);
                            }
                        }
                    }
                    finally
                    {
                        ClosePrinter(hPrinter);
                        hPrinter = IntPtr.Zero;
                    }
                }
                else
                {
                    int lastError = Marshal.GetLastWin32Error();
                    System.Diagnostics.Debug.WriteLine($"OpenPrinterW failed for '{szPrinterName}' with error code: {lastError}");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Exception in SendBytesToPrinter for '{szPrinterName}': {ex.Message}");
                bSuccess = false;
            }
            finally
            {
                if (pUnmanagedBytes != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(pUnmanagedBytes);
                }
            }
            
            return bSuccess;
        }

        /// <summary>
        /// Prints an Arabic test slip to an individual printer to verify connection, typography, and paper cutting.
        /// </summary>
        public static bool PrintTestSlip(string printerName, string printerRoleAr = "طابعة الكاشير")
        {
            if (string.IsNullOrWhiteSpace(printerName)) return false;

            var sampleItems = new List<POSOrderItem>
            {
                new POSOrderItem { ProductId = 1, NameAr = "فحص استجابة واتصال الطابعة", BasePrice = 0.00, Quantity = 1, Modifiers = "جاهزة للعمل", Note = "جودة عالية وسرعة فائقة" }
            };

            return PrintReceiptDirect(
                0,
                0,
                "مدير النظام",
                sampleItems,
                0,
                0,
                $"تم فحص اتصال {printerRoleAr} بنجاح\nالوقت: {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
                $"✅ فحص: {printerRoleAr}",
                printerName);
        }

        /// <summary>
        /// Prints visual element via WPF PrintQueue (supports BOTH local and UNC network printers,
        /// scales width proportionally to PrintableAreaWidth so 80mm receipts never clip!).
        /// </summary>
        public static bool PrintViaWpfQueue(FrameworkElement element, string printerName, string docTitle = "ROMA Cafe Receipt", bool openCashDrawer = false)
        {
            try
            {
                string cleanName = printerName.Trim();
                System.Printing.PrintQueue? queue = null;
                System.Printing.PrintServer? serverToDispose = null;

                try
                {
                    if (cleanName.StartsWith(@"\\", StringComparison.Ordinal))
                    {
                        int lastSlash = cleanName.LastIndexOf('\\');
                        if (lastSlash > 2)
                        {
                            string serverName = cleanName[..lastSlash];
                            string shareName = cleanName[(lastSlash + 1)..];
                            serverToDispose = new System.Printing.PrintServer(serverName);
                            queue = serverToDispose.GetPrintQueue(shareName);
                        }
                    }
                    else
                    {
                        serverToDispose = new System.Printing.LocalPrintServer();
                        queue = serverToDispose.GetPrintQueue(cleanName);
                    }

                    if (queue == null) return false;

                    PrintDialog printDialog = new PrintDialog { PrintQueue = queue };
                    double width = element.ActualWidth > 0 ? element.ActualWidth : element.DesiredSize.Width;
                    if (width <= 0 || double.IsNaN(width)) width = SettingsHelper.Current.ReceiptPaperWidth > 150 ? SettingsHelper.Current.ReceiptPaperWidth : 520;

                    element.Measure(new Size(width, double.PositiveInfinity));
                    double height = element.DesiredSize.Height;
                    if (height <= 0 || double.IsNaN(height)) height = 600;

                    element.Arrange(new Rect(0, 0, width, height));
                    element.UpdateLayout();

                    int finalWidth = (int)Math.Ceiling(width);
                    int finalHeight = (int)Math.Ceiling(height);

                    RenderTargetBitmap rtb = new RenderTargetBitmap(finalWidth, finalHeight, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(element);

                    double targetWidth = finalWidth;
                    double targetHeight = finalHeight;
                    double printableWidth = printDialog.PrintableAreaWidth;
                    if (printableWidth > 50 && targetWidth > printableWidth)
                    {
                        double scale = printableWidth / targetWidth;
                        targetWidth = printableWidth;
                        targetHeight = Math.Ceiling(finalHeight * scale);
                    }

                    Image printImage = new Image
                    {
                        Source = rtb,
                        Width = targetWidth,
                        Height = targetHeight,
                        Stretch = Stretch.Uniform,
                        FlowDirection = FlowDirection.LeftToRight
                    };
                    printImage.Measure(new Size(targetWidth, targetHeight));
                    printImage.Arrange(new Rect(0, 0, targetWidth, targetHeight));
                    printDialog.PrintVisual(printImage, docTitle);

                    if (openCashDrawer)
                    {
                        try { OpenCashDrawer(cleanName); } catch { }
                    }
                    return true;
                }
                finally
                {
                    queue?.Dispose();
                    serverToDispose?.Dispose();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in PrintViaWpfQueue for '{printerName}': {ex.Message}");
                return false;
            }
        }

        public static FontWeight ResolveFontWeight(string? weight)
        {
            if (string.IsNullOrWhiteSpace(weight)) return FontWeights.ExtraBold;
            return weight.Trim().ToLowerInvariant() switch
            {
                "black" or "ultra" or "heavy" or "عريض جداً (black)" => FontWeights.Black,
                "extrabold" or "ultra-bold" or "عريض مميز (extrabold)" => FontWeights.ExtraBold,
                "bold" or "عريض (bold)" => FontWeights.Bold,
                "semibold" or "semi-bold" or "نصف عريض (semibold)" => FontWeights.SemiBold,
                "medium" or "متوسط (medium)" => FontWeights.Medium,
                "normal" or "regular" or "عادي (normal)" => FontWeights.Normal,
                _ => FontWeights.ExtraBold
            };
        }

        public static int ResolveDarknessThreshold(string? darkness)
        {
            if (string.IsNullOrWhiteSpace(darkness)) return 225;
            return darkness.Trim().ToLowerInvariant() switch
            {
                "maximum" or "ultra" or "أقصى عمق وسواد (maximum)" => 242,
                "verydark" or "heavy" or "داكن جداً وعميق (very dark)" => 228,
                "dark" or "داكن (dark)" => 210,
                "normal" or "عادي (normal)" => 185,
                "light" or "فاتح (light)" => 160,
                _ => 225
            };
        }

        private static readonly ConcurrentDictionary<string, BitmapSource> _thermalLogoCache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Converts any logo (including dark burgundy backgrounds with cream emblems like ROMA Cafe)
        /// into a crisp, high-contrast black-on-white thermal bitmap so thermal printers NEVER print a solid black box.
        /// </summary>
        public static BitmapSource? PrepareLogoForThermalPrint(BitmapSource? source)
        {
            if (source == null) return null;
            try
            {
                BitmapSource bgra = source.Format == PixelFormats.Bgra32
                    ? source
                    : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

                int width = bgra.PixelWidth;
                int height = bgra.PixelHeight;
                if (width <= 0 || height <= 0) return source;

                int stride = width * 4;
                byte[] pixels = new byte[stride * height];
                bgra.CopyPixels(pixels, stride, 0);

                // Sample border pixels (top/bottom/left/right strips) to detect dark-background logos
                double borderLumSum = 0;
                int borderCount = 0;
                double maxLum = 0;
                double minLum = 255;

                int band = Math.Max(1, Math.Min(4, Math.Min(width, height) / 10));
                for (int y = 0; y < height; y++)
                {
                    bool isYBorder = y < band || y >= height - band;
                    for (int x = 0; x < width; x++)
                    {
                        int idx = y * stride + x * 4;
                        byte a = pixels[idx + 3];
                        if (a < 128) continue;

                        double lum = 0.114 * pixels[idx] + 0.587 * pixels[idx + 1] + 0.299 * pixels[idx + 2];
                        if (lum > maxLum) maxLum = lum;
                        if (lum < minLum) minLum = lum;

                        if (isYBorder || x < band || x >= width - band)
                        {
                            borderLumSum += lum;
                            borderCount++;
                        }
                    }
                }

                double avgBorderLum = borderCount > 0 ? borderLumSum / borderCount : 255;
                bool isDarkBackgroundWithLightArt = borderCount > 0 && avgBorderLum < 120 && (maxLum - avgBorderLum) >= 55;
                double invThreshold = avgBorderLum + (maxLum - avgBorderLum) * 0.45;

                byte[] output = new byte[stride * height];
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte b = pixels[i];
                    byte g = pixels[i + 1];
                    byte r = pixels[i + 2];
                    byte a = pixels[i + 3];

                    byte outVal;
                    if (isDarkBackgroundWithLightArt)
                    {
                        if (a < 96)
                        {
                            outVal = 255;
                        }
                        else
                        {
                            double lum = 0.114 * b + 0.587 * g + 0.299 * r;
                            outVal = lum >= invThreshold ? (byte)0 : (byte)255;
                        }
                    }
                    else
                    {
                        // Composite onto white for light/transparent logos
                        double alpha = a / 255.0;
                        double cb = b * alpha + 255.0 * (1.0 - alpha);
                        double cg = g * alpha + 255.0 * (1.0 - alpha);
                        double cr = r * alpha + 255.0 * (1.0 - alpha);
                        double lum = 0.114 * cb + 0.587 * cg + 0.299 * cr;
                        outVal = lum < 175 ? (byte)0 : (byte)255;
                    }

                    output[i] = outVal;
                    output[i + 1] = outVal;
                    output[i + 2] = outVal;
                    output[i + 3] = 255;
                }

                var result = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
                result.WritePixels(new Int32Rect(0, 0, width, height), output, stride, 0);
                result.Freeze();
                return result;
            }
            catch
            {
                return source;
            }
        }

        public static BitmapSource? GetThermalReceiptLogo(string? customLogoPath)
        {
            string key = string.IsNullOrWhiteSpace(customLogoPath)
                ? "pack://application:,,,/maine logo.png"
                : customLogoPath.Trim();

            if (_thermalLogoCache.TryGetValue(key, out var cached))
                return cached;

            BitmapSource? raw = null;
            if (!string.IsNullOrWhiteSpace(customLogoPath))
            {
                try { raw = ImageCacheHelper.GetImage(customLogoPath, 320); } catch { }
            }
            if (raw == null)
            {
                try { raw = ImageCacheHelper.GetImage("pack://application:,,,/maine logo.png", 320); } catch { }
            }

            if (raw == null) return null;
            var prepared = PrepareLogoForThermalPrint(raw);
            if (prepared != null)
            {
                _thermalLogoCache[key] = prepared;
            }
            return prepared;
        }

        /// <summary>
        /// Builds a self-contained, fully rendered visual receipt element with explicit layout and typography.
        /// Does NOT depend on un-evaluated Window templates, guaranteeing 100% complete items, modifiers, and notes.
        /// </summary>
        public static FrameworkElement BuildReceiptVisual(
            int tableNumber,
            int orderId,
            string cashierOrWaiterName,
            IEnumerable<POSOrderItem> items,
            double total,
            double discount = 0,
            string orderNotes = "",
            string headerBadge = "",
            double paperWidth = 0)
        {
            var settings = SettingsHelper.Current;
            double width = paperWidth > 150 ? paperWidth : (settings.ReceiptPaperWidth > 150 ? settings.ReceiptPaperWidth : 520);
            var fontFamily = new FontFamily(string.IsNullOrWhiteSpace(settings.ReceiptFontFamily) ? "Cairo, Tajawal, Segoe UI" : settings.ReceiptFontFamily);
            var baseWeight = ResolveFontWeight(settings.ReceiptFontWeight);
            var titleWeight = baseWeight == FontWeights.Normal ? FontWeights.Bold : (baseWeight == FontWeights.SemiBold ? FontWeights.ExtraBold : FontWeights.Black);
            int padding = settings.ReceiptPaperPadding >= 0 ? settings.ReceiptPaperPadding : 10;
            double headerFontSize = settings.ReceiptHeaderFontSize > 14 ? settings.ReceiptHeaderFontSize : 26;
            double itemFontSize = settings.ReceiptItemFontSize > 10 ? settings.ReceiptItemFontSize : 18;
            double priceFontSize = settings.ReceiptPriceFontSize > 12 ? settings.ReceiptPriceFontSize : 22;
            double notesFontSize = Math.Clamp(settings.ReceiptNotesFontSize > 0 ? settings.ReceiptNotesFontSize : 20, 12, 36);
            double dividerThickness = settings.ReceiptDividerThickness > 0.5 ? settings.ReceiptDividerThickness : 2.0;

            var rootBorder = new Border
            {
                Width = width,
                Background = Brushes.White,
                Padding = new Thickness(padding, padding + 4, padding, padding + 4),
                FlowDirection = FlowDirection.RightToLeft
            };
            TextElement.SetFontFamily(rootBorder, fontFamily);
            TextElement.SetForeground(rootBorder, Brushes.Black);

            var mainStack = new StackPanel();
            rootBorder.Child = mainStack;

            // Optional Header Badge (e.g. [🧾 فاتورة حساب] or [طلب مطبخ 🍳] or [طلب بار ☕])
            string effectiveBadge = headerBadge;
            if (string.IsNullOrWhiteSpace(effectiveBadge) && settings.ShowReceiptBadge)
            {
                effectiveBadge = !string.IsNullOrWhiteSpace(settings.ReceiptCashierBadge) ? settings.ReceiptCashierBadge : "🧾 فاتورة حساب";
            }

            if (!string.IsNullOrWhiteSpace(effectiveBadge))
            {
                var badgeBorder = new Border
                {
                    Background = Brushes.Black,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8, 7, 8, 7),
                    Margin = new Thickness(0, 0, 0, 8),
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                var badgeText = new TextBlock
                {
                    Text = effectiveBadge,
                    FontSize = Math.Max(15, headerFontSize - 5),
                    FontWeight = FontWeights.Black,
                    Foreground = Brushes.White,
                    TextAlignment = TextAlignment.Center
                };
                badgeBorder.Child = badgeText;
                mainStack.Children.Add(badgeBorder);
            }

            // Logo (automatically converted to crisp black-on-white thermal bitmap — never prints a solid black square!)
            if (settings.ShowReceiptLogo)
            {
                ImageSource? logoSource = GetThermalReceiptLogo(settings.ReceiptLogoPath);
                if (logoSource != null)
                {
                    double logoSize = Math.Max(30, Math.Min(140, settings.ReceiptLogoSize));
                    var img = new Image
                    {
                        Source = logoSource,
                        Width = logoSize,
                        Height = logoSize,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 0, 0, 6)
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    mainStack.Children.Add(img);
                }
            }

            // Shop Name & Subtitle
            string shopName = string.IsNullOrWhiteSpace(settings.ReceiptShopName) ? "ROMA Cafe" : settings.ReceiptShopName;
            var headerPanel = new StackPanel();

            headerPanel.Children.Add(new TextBlock
            {
                Text = shopName,
                FontSize = headerFontSize,
                FontWeight = titleWeight,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 2)
            });

            if (!string.IsNullOrWhiteSpace(settings.ReceiptSubtitle))
            {
                headerPanel.Children.Add(new TextBlock
                {
                    Text = settings.ReceiptSubtitle,
                    FontSize = 13,
                    FontWeight = baseWeight,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 3)
                });
            }

            if (settings.ReceiptShowHeaderBox)
            {
                var headerBox = new Border
                {
                    BorderBrush = Brushes.Black,
                    BorderThickness = new Thickness(1.5),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(0, 0, 0, 6),
                    Child = headerPanel
                };
                mainStack.Children.Add(headerBox);
            }
            else
            {
                mainStack.Children.Add(headerPanel);
            }

            // Phone & Address & Tax
            if (!string.IsNullOrWhiteSpace(settings.ReceiptPhone))
            {
                mainStack.Children.Add(new TextBlock
                {
                    Text = $"هاتف: {settings.ReceiptPhone}",
                    FontSize = 11.5,
                    FontWeight = baseWeight,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 2)
                });
            }
            if (!string.IsNullOrWhiteSpace(settings.ReceiptAddress))
            {
                mainStack.Children.Add(new TextBlock
                {
                    Text = settings.ReceiptAddress,
                    FontSize = 11.5,
                    FontWeight = baseWeight,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 2)
                });
            }
            if (!string.IsNullOrWhiteSpace(settings.ReceiptTaxNumber))
            {
                mainStack.Children.Add(new TextBlock
                {
                    Text = $"الرقم الضريبي: {settings.ReceiptTaxNumber}",
                    FontSize = 11,
                    FontWeight = baseWeight,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 4)
                });
            }

            // Order Metadata Grid (Table #, Order #, Cashier/Waiter, DateTime)
            var metaGrid = new Grid { Margin = new Thickness(0, 4, 0, 6) };
            metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var metaCol0 = new StackPanel();
            if (settings.ShowTableNumber && tableNumber > 0)
            {
                metaCol0.Children.Add(new TextBlock
                {
                    Text = $"طاولة #: {tableNumber}",
                    FontSize = 14,
                    FontWeight = titleWeight
                });
            }
            if (settings.ShowCashierName && !string.IsNullOrWhiteSpace(cashierOrWaiterName))
            {
                metaCol0.Children.Add(new TextBlock
                {
                    Text = $"المستخدم: {cashierOrWaiterName}",
                    FontSize = 12,
                    FontWeight = baseWeight,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            Grid.SetColumn(metaCol0, 0);
            metaGrid.Children.Add(metaCol0);

            var metaCol1 = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
            if (settings.ShowOrderNumber && orderId > 0)
            {
                metaCol1.Children.Add(new TextBlock
                {
                    Text = $"طلب رقم: #{orderId}",
                    FontSize = 13,
                    FontWeight = titleWeight
                });
            }
            if (settings.ShowDateTime)
            {
                metaCol1.Children.Add(new TextBlock
                {
                    Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    FontSize = 11,
                    FontWeight = baseWeight,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            Grid.SetColumn(metaCol1, 1);
            metaGrid.Children.Add(metaCol1);

            mainStack.Children.Add(metaGrid);

            // Separator line
            mainStack.Children.Add(CreateDivider(settings.ReceiptDividerStyle, dividerThickness));

            // Items List
            var itemsList = items?.ToList() ?? new List<POSOrderItem>();
            double calculatedSubTotal = 0;

            var itemsPanel = new StackPanel();
            foreach (var item in itemsList)
            {
                int qty = Math.Max(1, item.Quantity);
                double unitPrice = item.BasePrice;
                double itemTotal = unitPrice * qty;
                calculatedSubTotal += itemTotal;

                double priceColWidth = Math.Max(95, priceFontSize * 4.6);
                var itemGrid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Name & modifiers & notes
                itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // Price math (2 x 15)
                itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(priceColWidth, GridUnitType.Pixel) }); // Item Total

                var itemDetails = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
                
                // Item Name + Size
                string displayName = item.NameAr;
                if (!string.IsNullOrWhiteSpace(item.SelectedSize) && !displayName.Contains(item.SelectedSize, StringComparison.OrdinalIgnoreCase))
                {
                    displayName += $" ({item.SelectedSize})";
                }

                itemDetails.Children.Add(new TextBlock
                {
                    Text = displayName,
                    FontSize = itemFontSize,
                    FontWeight = baseWeight,
                    TextWrapping = TextWrapping.Wrap
                });

                // Modifiers
                if (settings.ShowItemModifiers && !string.IsNullOrWhiteSpace(item.Modifiers))
                {
                    itemDetails.Children.Add(new TextBlock
                    {
                        Text = $"[{item.Modifiers}]",
                        FontSize = Math.Max(10, itemFontSize - 2.5),
                        FontWeight = baseWeight,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(4, 1, 0, 0)
                    });
                }

                // Item Specific Note (bold & configurable size for crisp laser/thermal readability)
                if (settings.ShowItemNotes && !string.IsNullOrWhiteSpace(item.Note))
                {
                    itemDetails.Children.Add(new TextBlock
                    {
                        Text = $"📝 ملاحظة: {item.Note}",
                        FontSize = notesFontSize,
                        FontWeight = FontWeights.Black,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(4, 3, 0, 2)
                    });
                }

                Grid.SetColumn(itemDetails, 0);
                itemGrid.Children.Add(itemDetails);

                // Quantity & Price Math
                if (settings.ShowItemPriceMath)
                {
                    var mathText = new TextBlock
                    {
                        Text = $"{qty} ×",
                        FontSize = itemFontSize,
                        FontWeight = titleWeight,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0)
                    };
                    Grid.SetColumn(mathText, 1);
                    itemGrid.Children.Add(mathText);
                }

                // Item Total
                var totalText = new TextBlock
                {
                    Text = $"{itemTotal:F2} ₪",
                    FontSize = itemFontSize + 0.5,
                    FontWeight = settings.ReceiptBoldPrices ? FontWeights.Black : baseWeight,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                Grid.SetColumn(totalText, 2);
                itemGrid.Children.Add(totalText);

                itemsPanel.Children.Add(itemGrid);
            }

            mainStack.Children.Add(itemsPanel);

            // Separator line
            mainStack.Children.Add(CreateDivider(settings.ReceiptDividerStyle, dividerThickness));

            // Totals Calculation (handles 100%-discounted bills AND final custom-amount split receipts without double-subtracting discount!)
            bool isVirtualCustomSplitReceipt = discount > 0.01 &&
                items != null && items.Any() && items.All(i => i.ProductId <= 0) &&
                Math.Abs(calculatedSubTotal - total) < 0.05;
            double displaySubTotal = isVirtualCustomSplitReceipt
                ? Math.Round(total + discount, 2)
                : calculatedSubTotal;
            double finalTotal = isVirtualCustomSplitReceipt
                ? Math.Round(Math.Max(0, total), 2)
                : ((discount > 0.01)
                    ? Math.Max(0, Math.Round(calculatedSubTotal - discount, 2))
                    : (total > 0 ? total : Math.Max(0, calculatedSubTotal)));

            if (discount > 0.01)
            {
                // Subtotal
                var subGrid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                subGrid.Children.Add(new TextBlock { Text = "المجموع الفرعي:", FontSize = 13.5, FontWeight = baseWeight });
                var subVal = new TextBlock { Text = $"{displaySubTotal:F2} ₪", FontSize = 13.5, FontWeight = baseWeight };
                Grid.SetColumn(subVal, 1);
                subGrid.Children.Add(subVal);
                mainStack.Children.Add(subGrid);

                // Discount
                var discGrid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                discGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                discGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                discGrid.Children.Add(new TextBlock { Text = "الخصم المطبق:", FontSize = 13.5, FontWeight = baseWeight });
                var discVal = new TextBlock { Text = $"- {discount:F2} ₪", FontSize = 13.5, FontWeight = FontWeights.Black };
                Grid.SetColumn(discVal, 1);
                discGrid.Children.Add(discVal);
                mainStack.Children.Add(discGrid);
            }

            // Grand Total
            var grandGrid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grandGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grandGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var grandLabel = new TextBlock { Text = "المجموع الإجمالي:", FontSize = priceFontSize, FontWeight = titleWeight, VerticalAlignment = VerticalAlignment.Center };
            var grandVal = new TextBlock { Text = $"{finalTotal:F2} ₪", FontSize = priceFontSize + 6, FontWeight = FontWeights.Black, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(grandVal, 1);
            grandGrid.Children.Add(grandLabel);
            grandGrid.Children.Add(grandVal);
            mainStack.Children.Add(grandGrid);

            // General Order Notes (prominent box + configurable bold font size for kitchen/laser clarity)
            if (settings.ShowOrderNotes && !string.IsNullOrWhiteSpace(orderNotes))
            {
                var notesBorder = new Border
                {
                    BorderBrush = Brushes.Black,
                    BorderThickness = new Thickness(2.0),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 8, 0, 8)
                };
                var notesStack = new StackPanel();
                notesStack.Children.Add(new TextBlock
                {
                    Text = "📝 ملاحظات الطلب:",
                    FontSize = Math.Max(14, notesFontSize - 2),
                    FontWeight = FontWeights.Black
                });
                notesStack.Children.Add(new TextBlock
                {
                    Text = orderNotes,
                    FontSize = notesFontSize,
                    FontWeight = FontWeights.Black,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                });
                notesBorder.Child = notesStack;
                mainStack.Children.Add(notesBorder);
            }

            // Separator line
            mainStack.Children.Add(CreateDivider(settings.ReceiptDividerStyle, dividerThickness));

            // Footer Messages
            var footerPanel = new StackPanel();
            if (!string.IsNullOrWhiteSpace(settings.ReceiptFooterMsg))
            {
                footerPanel.Children.Add(new TextBlock
                {
                    Text = settings.ReceiptFooterMsg,
                    FontSize = 12.5,
                    FontWeight = titleWeight,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }
            if (!string.IsNullOrWhiteSpace(settings.ReceiptFooterSub))
            {
                footerPanel.Children.Add(new TextBlock
                {
                    Text = settings.ReceiptFooterSub,
                    FontSize = 10.5,
                    FontWeight = baseWeight,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }

            if (settings.ReceiptShowFooterBox && footerPanel.Children.Count > 0)
            {
                var footerBox = new Border
                {
                    BorderBrush = Brushes.Black,
                    BorderThickness = new Thickness(1.2),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(0, 4, 0, 0),
                    Child = footerPanel
                };
                mainStack.Children.Add(footerBox);
            }
            else
            {
                mainStack.Children.Add(footerPanel);
            }

            // Force layout measurements synchronously
            rootBorder.Measure(new Size(width, double.PositiveInfinity));
            rootBorder.Arrange(new Rect(0, 0, width, rootBorder.DesiredSize.Height));
            rootBorder.UpdateLayout();

            return rootBorder;
        }

        private static FrameworkElement CreateDivider(string? style, double thickness = 1.5)
        {
            var line = new Line
            {
                X1 = 0,
                Y1 = 0,
                X2 = 1,
                Y2 = 0,
                Stretch = Stretch.Fill,
                Stroke = Brushes.Black,
                StrokeThickness = Math.Max(0.5, thickness),
                Margin = new Thickness(0, 6, 0, 6),
                SnapsToDevicePixels = true
            };

            if (style == "Solid")
            {
                line.StrokeDashArray = new DoubleCollection { 1, 0 };
            }
            else if (style == "Dotted")
            {
                line.StrokeDashArray = new DoubleCollection { 1, 2 };
            }
            else
            {
                line.StrokeDashArray = new DoubleCollection { 4, 3 }; // Dashed
            }

            return line;
        }

        /// <summary>
        /// Prints directly to one or more printer names using ESC/POS direct printing.
        /// Note: openCashDrawer defaults to false so Kitchen/Bar/Card/Debt/Test prints NEVER pop the cash drawer!
        /// </summary>
        public static bool PrintReceiptDirect(
            int tableNumber,
            int orderId,
            string cashierOrWaiterName,
            IEnumerable<POSOrderItem> items,
            double total,
            double discount = 0,
            string orderNotes = "",
            string headerBadge = "",
            params string[] printerNames)
        {
            return PrintReceiptDirectWithOptions(tableNumber, orderId, cashierOrWaiterName, items, total, discount, orderNotes, headerBadge, openCashDrawer: false, requireAllPrinters: false, printerNames);
        }

        public static bool PrintReceiptDirectWithOptions(
            int tableNumber,
            int orderId,
            string cashierOrWaiterName,
            IEnumerable<POSOrderItem> items,
            double total,
            double discount,
            string orderNotes,
            string headerBadge,
            bool openCashDrawer,
            bool requireAllPrinters,
            params string[] printerNames)
        {
            if (printerNames == null || printerNames.Length == 0) return false;

            try
            {
                var targets = printerNames.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (targets.Count == 0) return false;

                var visual = BuildReceiptVisual(tableNumber, orderId, cashierOrWaiterName, items, total, discount, orderNotes, headerBadge);
                byte[]? baseBytes = null;
                byte[]? drawerBytes = null;
                if (SettingsHelper.Current.UseDirectPrinting)
                {
                    baseBytes = RenderVisualToEscPosBytes(visual, openCashDrawer: false);
                    if (openCashDrawer) drawerBytes = RenderVisualToEscPosBytes(visual, openCashDrawer: true);
                }

                bool anySuccess = false;
                bool allSuccess = true;

                foreach (var printer in targets)
                {
                    try
                    {
                        bool kickDrawer = openCashDrawer && IsPrimaryCashierPrinter(printer, targets);
                        bool ok;
                        if (SettingsHelper.Current.UseDirectPrinting && baseBytes != null)
                        {
                            byte[] toSend = (kickDrawer && drawerBytes != null) ? drawerBytes : baseBytes;
                            bool rawOk = SendBytesToPrinter(printer, toSend);
                            ok = rawOk || PrintViaWpfQueue(visual, printer, $"ROMA Cafe Table {tableNumber} Order #{orderId}", kickDrawer);
                        }
                        else
                        {
                            ok = PrintViaWpfQueue(visual, printer, $"ROMA Cafe Table {tableNumber} Order #{orderId}", kickDrawer);
                        }

                        if (ok) anySuccess = true;
                        else allSuccess = false;
                    }
                    catch (Exception ex)
                    {
                        allSuccess = false;
                        System.Diagnostics.Debug.WriteLine($"Error printing to '{printer}': {ex.Message}");
                    }
                }

                return requireAllPrinters ? allSuccess : anySuccess;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in PrintReceiptDirect: {ex.Message}");
                return false;
            }
        }

        public static bool PrintDirectEscPos(FrameworkElement element, string printerName, bool openCashDrawer = false)
        {
            if (string.IsNullOrWhiteSpace(printerName) || element == null) return false;

            try
            {
                byte[] printBytes = RenderVisualToEscPosBytes(element, openCashDrawer);
                bool rawSuccess = SendBytesToPrinter(printerName, printBytes);
                if (rawSuccess) return true;

                return PrintViaWpfQueue(element, printerName, "ROMA Cafe Receipt", openCashDrawer);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error printing ESC/POS for '{printerName}': {ex.Message}");
                return PrintViaWpfQueue(element, printerName, "ROMA Cafe Receipt", openCashDrawer);
            }
        }

        public static byte[] ConvertBitmapToEscPos(BitmapSource bitmapSource, int darknessThreshold = 225, bool openCashDrawer = false)
        {
            int width = bitmapSource.PixelWidth;
            int height = bitmapSource.PixelHeight;
            
            // Width in bytes must be a multiple of 8
            int widthBytes = (width + 7) / 8;
            int actualWidth = widthBytes * 8;
            
            // Convert to 8-bit grayscale bitmap
            FormatConvertedBitmap grayBitmap = new FormatConvertedBitmap(bitmapSource, PixelFormats.Gray8, null, 0);
            
            int stride = actualWidth; // 1 byte per pixel
            byte[] pixels = new byte[stride * height];
            grayBitmap.CopyPixels(pixels, stride, 0);
            
            int dataLength = widthBytes * height;
            byte[] imageData = new byte[dataLength];
            
            // Threshold conversion (Black = 1, White = 0) with selectable darkness depth
            for (int y = 0; y < height; y++)
            {
                for (int xByte = 0; xByte < widthBytes; xByte++)
                {
                    byte value = 0;
                    for (int bit = 0; bit < 8; bit++)
                    {
                        int px = xByte * 8 + bit;
                        if (px < width)
                        {
                            int pixelIndex = y * stride + px;
                            byte grayValue = pixels[pixelIndex];
                            if (grayValue < darknessThreshold)
                            {
                                value |= (byte)(1 << (7 - bit));
                            }
                        }
                    }
                    imageData[y * widthBytes + xByte] = value;
                }
            }
            
            List<byte> command = new List<byte>();
            
            // 1. Initialize printer
            command.AddRange(new byte[] { 0x1B, 0x40 });
            
            // 2. Align Center
            command.AddRange(new byte[] { 0x1B, 0x61, 0x01 });
            
            // 3. Set line spacing to 0 to prevent gaps between raster bands
            command.AddRange(new byte[] { 0x1B, 0x33, 0x00 });
            
            // 4. GS v 0 Command (Band-chunked in 256px strips to prevent thermal printer RAM overflow on long bills)
            const int bandHeight = 256;
            byte m = 0; // Normal density
            byte xL = (byte)(widthBytes % 256);
            byte xH = (byte)(widthBytes / 256);

            for (int yOffset = 0; yOffset < height; yOffset += bandHeight)
            {
                int currentBandHeight = Math.Min(bandHeight, height - yOffset);
                byte yL = (byte)(currentBandHeight % 256);
                byte yH = (byte)(currentBandHeight / 256);

                command.AddRange(new byte[] { 0x1D, 0x76, 0x30, m, xL, xH, yL, yH });
                int byteOffset = yOffset * widthBytes;
                int bandBytes = currentBandHeight * widthBytes;
                for (int i = 0; i < bandBytes; i++)
                {
                    command.Add(imageData[byteOffset + i]);
                }
            }
            
            // 5. Restore default line spacing
            command.AddRange(new byte[] { 0x1B, 0x32 });
            
            // 6. Feed and cut paper (GS V 66 80)
            command.AddRange(new byte[] { 0x1D, 0x56, 0x42, 0x50 });
            
            // 7. Kick-out cash drawer ONLY when explicitly requested (Cash payment)
            if (openCashDrawer)
            {
                command.AddRange(new byte[] { 0x1B, 0x70, 0x00, 0x19, 0xFA });
            }
            
            return command.ToArray();
        }

        public static byte[] GetTestReceiptBytes()
        {
            List<byte> command = new List<byte>();
            
            // Initialize
            command.AddRange(new byte[] { 0x1B, 0x40 });
            
            // Align center
            command.AddRange(new byte[] { 0x1B, 0x61, 0x01 });
            
            // Double height & width for header
            command.AddRange(new byte[] { 0x1D, 0x21, 0x11 });
            command.AddRange(System.Text.Encoding.UTF8.GetBytes("ROMA Cafe\n"));
            
            // Normal size
            command.AddRange(new byte[] { 0x1D, 0x21, 0x00 });
            command.AddRange(System.Text.Encoding.UTF8.GetBytes("POS Test Print Successful!\n"));
            command.AddRange(System.Text.Encoding.UTF8.GetBytes("--------------------------------\n"));
            command.AddRange(System.Text.Encoding.UTF8.GetBytes($"Date: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n"));
            command.AddRange(System.Text.Encoding.UTF8.GetBytes("--------------------------------\n\n\n\n"));
            
            // Feed & cut
            command.AddRange(new byte[] { 0x1D, 0x56, 0x42, 0x30 });
            
            // Kick drawer
            command.AddRange(new byte[] { 0x1B, 0x70, 0x00, 0x19, 0xFA });
            
            return command.ToArray();
        }
    }
}
