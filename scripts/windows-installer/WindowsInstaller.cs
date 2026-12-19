using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

internal static class WindowsInstaller
{
    private const int Yes = 6;
    private const uint YesNoQuestion = 0x00000024;
    private const uint Information = 0x00000040;
    private const uint Error = 0x00000010;

    [STAThread]
    private static int Main()
    {
        if (MessageBox(IntPtr.Zero,
                "Install Ascending Spider for the current Windows user?",
                "Ascending Spider Setup",
                YesNoQuestion) != Yes)
        {
            return 0;
        }

        try
        {
            Install();
            MessageBox(IntPtr.Zero,
                "Ascending Spider was installed. You can start it from the Start menu.",
                "Ascending Spider Setup",
                Information);
            return 0;
        }
        catch (Exception exception)
        {
            MessageBox(IntPtr.Zero,
                "Installation failed:\r\n" + exception.Message,
                "Ascending Spider Setup",
                Error);
            return 1;
        }
    }

    private static void Install()
    {
        string installRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "Ascending Spider");
        string startMenu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            "Ascending Spider");
        Directory.CreateDirectory(installRoot);
        Directory.CreateDirectory(startMenu);

        using (Stream payload = Assembly.GetExecutingAssembly()
                   .GetManifestResourceStream("AscendingSpider.Payload.zip"))
        {
            if (payload == null)
            {
                throw new InvalidOperationException("The game payload is missing from this installer.");
            }

            using (ZipArchive archive = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                ExtractArchive(archive, installRoot);
            }
        }

        string gamePath = Path.Combine(installRoot, "AscendingSpider.exe");
        if (!File.Exists(gamePath))
        {
            throw new FileNotFoundException("The game executable was not found after extraction.");
        }

        WriteUninstaller(installRoot);
        CreateStartMenuShortcut(gamePath, installRoot, startMenu);
        RegisterUninstaller(installRoot);
    }

    private static void ExtractArchive(ZipArchive archive, string installRoot)
    {
        string rootPrefix = Path.GetFullPath(installRoot).TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string relativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            string destination = Path.GetFullPath(Path.Combine(installRoot, relativePath));
            if (!destination.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The game archive contains an invalid path.");
            }

            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using (Stream source = entry.Open())
            using (FileStream target = new FileStream(destination, FileMode.Create, FileAccess.Write))
            {
                source.CopyTo(target);
            }
        }
    }

    private static void WriteUninstaller(string installRoot)
    {
        string script = @"$ErrorActionPreference = 'Continue'
$installRoot = $PSScriptRoot
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Ascending Spider'
Remove-Item -LiteralPath $startMenu -Recurse -Force
Remove-Item -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AscendingSpider' -Recurse -Force
$command = '/c timeout /t 2 /nobreak >nul & rmdir /s /q ""' + $installRoot + '""'
Start-Process -FilePath $env:ComSpec -ArgumentList $command -WindowStyle Hidden";
        File.WriteAllText(
            Path.Combine(installRoot, "uninstall.ps1"),
            script + Environment.NewLine,
            new System.Text.UTF8Encoding(false));
    }

    private static void CreateStartMenuShortcut(string gamePath, string installRoot, string startMenu)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
        {
            throw new InvalidOperationException("Windows Script Host is unavailable.");
        }

        object shell = Activator.CreateInstance(shellType);
        if (shell == null)
        {
            throw new InvalidOperationException("Could not create the Start menu shortcut.");
        }

        try
        {
            string shortcutPath = Path.Combine(startMenu, "Ascending Spider.lnk");
            object shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { shortcutPath });
            Type shortcutType = shortcut.GetType();
            shortcutType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { gamePath });
            shortcutType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { installRoot });
            shortcutType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { gamePath + ",0" });
            shortcutType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, new object[0]);
            Marshal.FinalReleaseComObject(shortcut);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static void RegisterUninstaller(string installRoot)
    {
        object[] versionAttributes = Assembly.GetExecutingAssembly().GetCustomAttributes(
            typeof(AssemblyInformationalVersionAttribute),
            false);
        string displayVersion = versionAttributes.Length == 0
            ? Assembly.GetExecutingAssembly().GetName().Version.ToString(3)
            : ((AssemblyInformationalVersionAttribute)versionAttributes[0]).InformationalVersion;

        using (RegistryKey uninstallKey = Registry.CurrentUser.CreateSubKey(
                   @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AscendingSpider"))
        {
            uninstallKey.SetValue("DisplayName", "Ascending Spider");
            uninstallKey.SetValue("DisplayVersion", displayVersion);
            uninstallKey.SetValue("Publisher", "game by fork");
            uninstallKey.SetValue("InstallLocation", installRoot);
            uninstallKey.SetValue(
                "UninstallString",
                "powershell.exe -NoProfile -ExecutionPolicy Bypass -File \""
                    + Path.Combine(installRoot, "uninstall.ps1") + "\"");
            uninstallKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
            uninstallKey.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBox(IntPtr window, string text, string caption, uint type);
}
