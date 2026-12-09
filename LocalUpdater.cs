using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace imgsaver
{
    public class UpdaterSettings
    {
        public string SourceFolder { get; set; } = LocalUpdater.DefaultSourceFolder;
    }

    public static class LocalUpdater
    {
        public const string DefaultSourceFolder = @"C:\Users\reza\source\repos\imgsaver\imgsaver\bin\Release\net8.0-windows";
        private const string SettingsFileName = "updater_settings.json";

        public static string CurrentAppDirectory =>
            Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        public static UpdaterSettings LoadSettings()
        {
            try
            {
                string path = DataPathManager.GetSettingsFilePath(SettingsFileName);
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    var loaded = JsonSerializer.Deserialize<UpdaterSettings>(json);
                    if (loaded != null && !string.IsNullOrWhiteSpace(loaded.SourceFolder))
                        return loaded;
                }
            }
            catch { }

            return new UpdaterSettings { SourceFolder = DefaultSourceFolder };
        }

        public static void SaveSettings(UpdaterSettings settings)
        {
            try
            {
                string path = DataPathManager.GetSettingsFilePath(SettingsFileName);
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(path, json);
            }
            catch { }
        }

        public static (bool IsValid, string Message) ValidateSourceFolder(string? sourceFolder)
        {
            if (string.IsNullOrWhiteSpace(sourceFolder))
                return (false, "مسیر پوشه آپدیت خالی است.");

            string normalizedSource;
            try
            {
                normalizedSource = Path.GetFullPath(sourceFolder.Trim())
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception ex)
            {
                return (false, $"مسیر انتخاب‌شده نامعتبر است: {ex.Message}");
            }

            if (!Directory.Exists(normalizedSource))
                return (false, $"پوشه منبع یافت نشد:\n{normalizedSource}");

            if (string.Equals(normalizedSource, CurrentAppDirectory, StringComparison.OrdinalIgnoreCase))
                return (false, "پوشه منبع نمی‌تواند همان پوشه فعلی برنامه باشد.");

            string exePath = Path.Combine(normalizedSource, "imgsaver.exe");
            string dllPath = Path.Combine(normalizedSource, "imgsaver.dll");
            if (!File.Exists(exePath) || !File.Exists(dllPath))
                return (false, "در پوشه انتخاب‌شده فایل‌های اصلی برنامه (imgsaver.exe و imgsaver.dll) یافت نشد.");

            return (true, normalizedSource);
        }

        public static (bool HasNewerBuild, string StatusText) CheckBuildStatus(string? sourceFolder)
        {
            var (isValid, result) = ValidateSourceFolder(sourceFolder);
            if (!isValid)
                return (false, $"⚠️ {result.Replace("\n", " ")}");

            try
            {
                string sourceDll = Path.Combine(result, "imgsaver.dll");
                string currentDll = Path.Combine(CurrentAppDirectory, "imgsaver.dll");

                if (!File.Exists(currentDll))
                    return (true, "📦 آماده بروزرسانی از پوشه انتخاب‌شده.");

                DateTime sourceTime = File.GetLastWriteTime(sourceDll);
                DateTime currentTime = File.GetLastWriteTime(currentDll);

                if (sourceTime > currentTime.AddSeconds(2))
                    return (true, $"✨ بیلد جدیدتر موجود است ({sourceTime:yyyy-MM-dd HH:mm})");

                return (false, $"✓ فایل‌های فعلی با پوشه منبع هم‌زمان هستند ({currentTime:yyyy-MM-dd HH:mm})");
            }
            catch
            {
                return (false, "ℹ️ وضعیت نسخه قابل بررسی نیست.");
            }
        }

        /// <summary>
        /// Launches an external detached updater script that waits for the current process to exit,
        /// copies only public program files (strictly preserving data/, logs/, and data_location.json),
        /// and restarts the updated application.
        /// </summary>
        public static void LaunchUpdaterAndShutdown(string sourceFolder)
        {
            var (isValid, normalizedSource) = ValidateSourceFolder(sourceFolder);
            if (!isValid)
                throw new InvalidOperationException(normalizedSource);

            SaveSettings(new UpdaterSettings { SourceFolder = normalizedSource });

            string targetDir = CurrentAppDirectory;
            int currentPid = Environment.ProcessId;
            string tempScriptPath = Path.Combine(Path.GetTempPath(), $"imgsaver_updater_{currentPid}.cmd");
            string targetExe = Path.Combine(targetDir, "imgsaver.exe");

            // Use UTF-8 / ASCII-safe script with robocopy exclusions so user data is NEVER touched.
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine("setlocal");
            sb.AppendLine($"set \"SOURCE={normalizedSource}\"");
            sb.AppendLine($"set \"TARGET={targetDir}\"");
            sb.AppendLine($"set \"TARGET_EXE={targetExe}\"");
            sb.AppendLine($"set \"PID_TO_WAIT={currentPid}\"");
            sb.AppendLine();
            sb.AppendLine("echo Waiting for imgsaver to close...");
            sb.AppendLine("set /a WAIT_COUNT=0");
            sb.AppendLine(":wait_loop");
            sb.AppendLine("tasklist /FI \"PID eq %PID_TO_WAIT%\" 2>NUL | find /I \"%PID_TO_WAIT%\" >NUL");
            sb.AppendLine("if not errorlevel 1 (");
            sb.AppendLine("    set /a WAIT_COUNT+=1");
            sb.AppendLine("    if %WAIT_COUNT% LSS 30 (");
            sb.AppendLine("        timeout /t 1 /nobreak >NUL");
            sb.AppendLine("        goto wait_loop");
            sb.AppendLine("    )");
            sb.AppendLine(")");
            sb.AppendLine();
            sb.AppendLine("timeout /t 1 /nobreak >NUL");
            sb.AppendLine("echo Updating program files (preserving data, profiles, and user settings)...");
            sb.AppendLine("robocopy \"%SOURCE%\" \"%TARGET%\" /E /R:5 /W:1 /NP /XD \"data\" \"logs\" /XF \"data_location.json\" \"startup_perf.log\" \"Browser_Debug_Log.txt\" \"*.log\"");
            sb.AppendLine("if %ERRORLEVEL% GEQ 8 (");
            sb.AppendLine("    echo.");
            sb.AppendLine("    echo [ERROR] Update failed with robocopy exit code %ERRORLEVEL%.");
            sb.AppendLine("    echo Your data folder was not modified.");
            sb.AppendLine("    pause");
            sb.AppendLine("    goto cleanup");
            sb.AppendLine(")");
            sb.AppendLine();
            sb.AppendLine("echo Update completed! Restarting imgsaver...");
            sb.AppendLine("start \"\" \"%TARGET_EXE%\"");
            sb.AppendLine();
            sb.AppendLine(":cleanup");
            sb.AppendLine("(goto) 2>nul & del \"%~f0\"");

            File.WriteAllText(tempScriptPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{tempScriptPath}\"\"",
                UseShellExecute = true,
                CreateNoWindow = false,
                WindowStyle = ProcessWindowStyle.Minimized
            };

            Process.Start(psi);
        }
    }
}
