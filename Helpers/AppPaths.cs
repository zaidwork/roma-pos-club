using System;
using System.IO;

namespace DoubleShoter.Helpers
{
    public static class AppPaths
    {
        public static string AppDataFolder { get; private set; } = string.Empty;
        public static string DbPath { get; private set; } = string.Empty;
        public static string SettingsPath { get; private set; } = string.Empty;
        public static string ImagesPath { get; private set; } = string.Empty;
        public static string LogPath { get; private set; } = string.Empty;
        public static string OldLogPath { get; private set; } = string.Empty;

        public static string AutoBackupsPath { get; private set; } = string.Empty;

        static AppPaths()
        {
            string? overrideDir = Environment.GetEnvironmentVariable("ROMA_APPDATA_OVERRIDE");
            string root = !string.IsNullOrWhiteSpace(overrideDir)
                ? overrideDir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RomaCafe");
            ConfigurePaths(root);
        }

        public static void ConfigurePaths(string rootFolder)
        {
            AppDataFolder = rootFolder;
            DbPath = Path.Combine(AppDataFolder, "roma_cafe.db");
            SettingsPath = Path.Combine(AppDataFolder, "app_settings.json");
            ImagesPath = Path.Combine(AppDataFolder, "Images");
            AutoBackupsPath = Path.Combine(AppDataFolder, "AutoBackups");
            LogPath = Path.Combine(AppDataFolder, "crash.log");
            OldLogPath = Path.Combine(AppDataFolder, "crash.old.log");
        }

        public static void EnsureDirectoriesCreated()
        {
            try
            {
                if (!Directory.Exists(AppDataFolder))
                {
                    Directory.CreateDirectory(AppDataFolder);
                }
                if (!Directory.Exists(ImagesPath))
                {
                    Directory.CreateDirectory(ImagesPath);
                }
                if (!Directory.Exists(AutoBackupsPath))
                {
                    Directory.CreateDirectory(AutoBackupsPath);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to ensure directories: {ex.Message}");
            }
        }

        public static void MigrateIfNeeded(bool forceOverwriteImages = false)
        {
            try
            {
                EnsureDirectoriesCreated();

                string oldBaseDir = AppDomain.CurrentDomain.BaseDirectory;
                string oldDbPath = Path.Combine(oldBaseDir, "roma_cafe.db");
                if (!File.Exists(oldDbPath)) oldDbPath = Path.Combine(oldBaseDir, "double_shoter.db");
                string oldSettingsPath = Path.Combine(oldBaseDir, "app_settings.json");
                string oldImagesPath = Path.Combine(oldBaseDir, "Images");

                // 1. Migrate Database (if not present in AppData, including WAL/SHM siblings if present)
                if (File.Exists(oldDbPath) && !File.Exists(DbPath))
                {
                    try
                    {
                        File.Copy(oldDbPath, DbPath, false);
                        if (File.Exists(oldDbPath + "-wal")) File.Copy(oldDbPath + "-wal", DbPath + "-wal", true);
                        if (File.Exists(oldDbPath + "-shm")) File.Copy(oldDbPath + "-shm", DbPath + "-shm", true);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to migrate database: {ex.Message}");
                    }
                }

                // 2. Migrate Settings (if not present in AppData)
                if (File.Exists(oldSettingsPath) && !File.Exists(SettingsPath))
                {
                    try
                    {
                        File.Copy(oldSettingsPath, SettingsPath, false);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to migrate settings: {ex.Message}");
                    }
                }

                // 2b. Sync official menu JSON to AppData
                string oldMenuJsonPath = Path.Combine(oldBaseDir, "roma_menu.json");
                string destMenuJsonPath = Path.Combine(AppDataFolder, "roma_menu.json");
                if (File.Exists(oldMenuJsonPath))
                {
                    try
                    {
                        File.Copy(oldMenuJsonPath, destMenuJsonPath, true);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to sync menu json: {ex.Message}");
                    }
                }

                // 3. Migrate Images from BaseDirectory\Images to AppData\Images
                // Only copy missing images on normal startup so owner custom photos are NEVER clobbered!
                if (Directory.Exists(oldImagesPath))
                {
                    try
                    {
                        foreach (string file in Directory.GetFiles(oldImagesPath, "*.*", SearchOption.AllDirectories))
                        {
                            string fileName = Path.GetFileName(file);
                            if (string.IsNullOrEmpty(fileName)) continue;

                            string destFile = Path.Combine(ImagesPath, fileName);
                            if (forceOverwriteImages || !File.Exists(destFile))
                            {
                                File.Copy(file, destFile, forceOverwriteImages);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to migrate images: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error during migration: {ex.Message}");
            }
        }
    }
}
