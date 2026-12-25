using System;
using System.Configuration;
using System.Data;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;

namespace DoubleShoter;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private System.Threading.Mutex? _singleInstanceMutex;
    private bool _ownsMutex = false;

    protected override void OnStartup(StartupEventArgs e)
    {
        try
        {
            _singleInstanceMutex = new System.Threading.Mutex(true, @"Global\RomaCafeMutex", out bool createdNew);
            _ownsMutex = createdNew;
            if (!createdNew)
            {
                MessageBox.Show(
                    "برنامج ROMA Cafe يعمل بالفعل حالياً.\nيرجى التحقق من شريط المهام أو إغلاق النسخة المفتوحة أولاً.",
                    "البرنامج يعمل بالفعل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information,
                    MessageBoxResult.OK,
                    MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                Shutdown();
                return;
            }
        }
        catch (Exception exMutex)
        {
            LogException(exMutex, "SingleInstanceMutex");
        }

        try
        {
            // 1. Ensure directories exist and migrate bundled files from setup/installer immediately
            DoubleShoter.Helpers.AppPaths.EnsureDirectoriesCreated();
            DoubleShoter.Helpers.AppPaths.MigrateIfNeeded();

            DoubleShoter.Helpers.SettingsHelper.Load();
            if (DoubleShoter.Helpers.SettingsHelper.Current.EnableHardwareAcceleration)
            {
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.Default;
            }
            else
            {
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            }
        }
        catch
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }

        AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
        {
            LogException(args.ExceptionObject as Exception, "AppDomain Unhandled Exception");
        };

        DispatcherUnhandledException += (sender, args) =>
        {
            LogException(args.Exception, "Dispatcher Unhandled Exception");
            args.Handled = true;
            MessageBox.Show($"حدث خطأ غير متوقع في النظام:\n{args.Exception.Message}\n\nتم حفظ التفاصيل في crash.log", "خطأ في النظام", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        };

        TaskScheduler.UnobservedTaskException += (sender, args) =>
        {
            LogException(args.Exception, "TaskScheduler Unobserved Exception");
        };

        // Check available disk space and alert user if space is critically low (less than 500MB)
        try
        {
            if (!DataAccess.DatabaseHelper.CheckAvailableDiskSpace(out long freeBytes))
            {
                double freeMb = freeBytes / (1024.0 * 1024.0);
                MessageBox.Show($"تحذير: المساحة المتوفرة على القرص منخفضة جداً ({freeMb:F1} ميجابايت). يرجى تفريغ بعض المساحة فوراً لضمان عدم تلف قاعدة البيانات أو توقف النظام.", "تحذير مساحة القرص", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
        }
        catch (Exception exDisk)
        {
            LogException(exDisk, "Disk Space Check Startup");
        }

        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        // Cloud sync is started inside MainViewModel right after DatabaseHelper.InitializeDatabase() completes
        // so background sync NEVER races ahead of table creation or DB self-healing on startup.
        base.OnStartup(e);
    }

    public bool ReacquireSingleInstanceMutex()
    {
        if (_ownsMutex && _singleInstanceMutex != null) return true;
        try
        {
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = new System.Threading.Mutex(true, @"Global\RomaCafeMutex", out bool createdNew);
            _ownsMutex = createdNew;
            return createdNew;
        }
        catch
        {
            _ownsMutex = false;
            return false;
        }
    }

    public void ReleaseSingleInstanceMutexForUpdate()
    {
        try
        {
            if (_ownsMutex)
            {
                _singleInstanceMutex?.ReleaseMutex();
                _ownsMutex = false;
            }
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            DoubleShoter.Services.SupabaseSyncService.Instance.Stop();
        }
        catch { }

        ReleaseSingleInstanceMutexForUpdate();

        base.OnExit(e);
    }

    private void LogException(Exception? ex, string source)
    {
        if (ex == null) return;
        try
        {
            string logPath = DoubleShoter.Helpers.AppPaths.LogPath;
            
            // Ensure the directory exists before writing to it
            var dir = Path.GetDirectoryName(logPath);
            if (dir != null && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            
            // Log rotation: cap size at 5MB to prevent infinite growth
            if (File.Exists(logPath))
            {
                var fileInfo = new FileInfo(logPath);
                if (fileInfo.Length > 5 * 1024 * 1024)
                {
                    try
                    {
                        string oldLogPath = DoubleShoter.Helpers.AppPaths.OldLogPath;
                        if (File.Exists(oldLogPath))
                        {
                            File.Delete(oldLogPath);
                        }
                        File.Move(logPath, oldLogPath);
                    }
                    catch { }
                }
            }

            string logText = $"[{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}] Source: {source}\nMessage: {ex.Message}\nStackTrace:\n{ex.StackTrace}\n";
            if (ex.InnerException != null)
            {
                logText += $"Inner Exception: {ex.InnerException.Message}\nInner StackTrace:\n{ex.InnerException.StackTrace}\n";
            }
            logText += new string('=', 80) + "\n";
            File.AppendAllText(logPath, logText);
        }
        catch { }
    }

    [DllImport("kernel32.dll", EntryPoint = "SetProcessWorkingSetSize", SetLastError = true)]
    private static extern int SetProcessWorkingSetSize(IntPtr process, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);

    public void MinimizeMemoryFootprint()
    {
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                using (var currentProcess = System.Diagnostics.Process.GetCurrentProcess())
                {
                    SetProcessWorkingSetSize(currentProcess.Handle, (IntPtr)(-1), (IntPtr)(-1));
                }
            }
        }
        catch (Exception ex)
        {
            LogException(ex, "MinimizeMemoryFootprint");
        }
    }
}

