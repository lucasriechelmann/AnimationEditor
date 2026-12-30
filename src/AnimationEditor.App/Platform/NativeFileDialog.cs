using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AnimationEditor.App.Platform;

/// <summary>
/// Cross-platform native Open/Save file dialogs:
/// - Windows: Win32 comdlg32.dll (zero dependencies)
/// - Ubuntu/Linux: zenity (GNOME default) with automatic kdialog (KDE) fallback
/// - macOS: osascript
/// </summary>
public static class NativeFileDialog
{
    private const int OFN_FILEMUSTEXIST = 0x00001000;
    private const int OFN_PATHMUSTEXIST = 0x00000800;
    private const int OFN_NOCHANGEDIR = 0x00000008;
    private const int OFN_OVERWRITEPROMPT = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAME
    {
        public int lStructSize;
        public nint hwndOwner;
        public nint hInstance;
        public string lpstrFilter;
        public string? lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public nint lpstrFile;
        public int nMaxFile;
        public nint lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir;
        public string? lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string? lpstrDefExt;
        public nint lCustData;
        public nint lpfnHook;
        public string? lpTemplateName;
        public nint pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAME ofn);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetSaveFileNameW(ref OPENFILENAME ofn);

    public static string? OpenFile(string title, string filter, string? initialDir = null)
    {
        if (OperatingSystem.IsWindows())
            return OpenFileWindows(title, filter, initialDir);
        if (OperatingSystem.IsLinux())
            return OpenFileLinux(title, filter, initialDir);
        if (OperatingSystem.IsMacOS())
            return OpenFileMacOS(title);
        return null;
    }

    public static string? SaveFile(string title, string filter, string defaultExt, string defaultFileName = "", string? initialDir = null)
    {
        if (OperatingSystem.IsWindows())
            return SaveFileWindows(title, filter, defaultExt, defaultFileName, initialDir);
        if (OperatingSystem.IsLinux())
            return SaveFileLinux(title, filter, defaultExt, defaultFileName, initialDir);
        if (OperatingSystem.IsMacOS())
            return SaveFileMacOS(title, defaultFileName);
        return null;
    }

    private static string? OpenFileWindows(string title, string filter, string? initialDir)
    {
        const int maxChars = 4096;
        nint buffer = Marshal.AllocHGlobal(maxChars * 2);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            var ofn = new OPENFILENAME
            {
                lStructSize = Marshal.SizeOf<OPENFILENAME>(),
                lpstrFilter = filter,
                lpstrFile = buffer,
                nMaxFile = maxChars,
                lpstrInitialDir = initialDir,
                lpstrTitle = title,
                Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR
            };

            return GetOpenFileNameW(ref ofn) ? Marshal.PtrToStringUni(buffer) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? SaveFileWindows(string title, string filter, string defaultExt, string defaultFileName, string? initialDir)
    {
        const int maxChars = 4096;
        nint buffer = Marshal.AllocHGlobal(maxChars * 2);
        try
        {
            for (int i = 0; i < maxChars; i++) Marshal.WriteInt16(buffer, i * 2, 0);
            if (!string.IsNullOrEmpty(defaultFileName))
            {
                for (int i = 0; i < Math.Min(defaultFileName.Length, maxChars - 1); i++)
                    Marshal.WriteInt16(buffer, i * 2, defaultFileName[i]);
            }

            var ofn = new OPENFILENAME
            {
                lStructSize = Marshal.SizeOf<OPENFILENAME>(),
                lpstrFilter = filter,
                lpstrFile = buffer,
                nMaxFile = maxChars,
                lpstrInitialDir = initialDir,
                lpstrTitle = title,
                lpstrDefExt = defaultExt,
                Flags = OFN_PATHMUSTEXIST | OFN_OVERWRITEPROMPT | OFN_NOCHANGEDIR
            };

            return GetSaveFileNameW(ref ofn) ? Marshal.PtrToStringUni(buffer) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? OpenFileLinux(string title, string winFilter, string? initialDir)
    {
        var zenityArgs = new List<string> { "--file-selection", $"--title={title}" };
        if (!string.IsNullOrEmpty(initialDir))
            zenityArgs.Add($"--filename={initialDir.TrimEnd('/')}/");

        foreach (var (name, patterns) in ParseWinFilter(winFilter))
        {
            string expanded = ExpandCaseInsensitiveGlobs(patterns);
            zenityArgs.Add($"--file-filter={name} | {expanded}");
        }

        if (TryRunDialogProcess("zenity", zenityArgs, out string? selected))
            return selected;

        // Fallback for KDE / Kubuntu
        var kArgs = new List<string> { "--getopenfilename", initialDir ?? ".", "--title", title };
        return TryRunDialogProcess("kdialog", kArgs, out selected) ? selected : null;
    }

    private static string? SaveFileLinux(string title, string winFilter, string defaultExt, string defaultFileName, string? initialDir)
    {
        string baseDir = string.IsNullOrEmpty(initialDir) ? Directory.GetCurrentDirectory() : initialDir;
        string suggestedPath = string.IsNullOrEmpty(defaultFileName)
            ? baseDir.TrimEnd('/') + "/"
            : Path.Combine(baseDir, defaultFileName);

        var zenityArgs = new List<string>
        {
            "--file-selection",
            "--save",
            "--confirm-overwrite",
            $"--title={title}",
            $"--filename={suggestedPath}"
        };

        foreach (var (name, patterns) in ParseWinFilter(winFilter))
        {
            string expanded = ExpandCaseInsensitiveGlobs(patterns);
            zenityArgs.Add($"--file-filter={name} | {expanded}");
        }

        if (TryRunDialogProcess("zenity", zenityArgs, out string? selected))
            return EnsureExtension(selected, defaultExt);

        var kArgs = new List<string> { "--getsavefilename", suggestedPath, "--title", title };
        return TryRunDialogProcess("kdialog", kArgs, out selected) ? EnsureExtension(selected, defaultExt) : null;
    }

    private static string? OpenFileMacOS(string title)
    {
        string script = $"POSIX path of (choose file with prompt \"{title.Replace("\"", "\\\"")}\")";
        return TryRunDialogProcess("osascript", ["-e", script], out string? selected) ? selected : null;
    }

    private static string? SaveFileMacOS(string title, string defaultFileName)
    {
        string script = $"POSIX path of (choose file name with prompt \"{title.Replace("\"", "\\\"")}\" default name \"{defaultFileName.Replace("\"", "\\\"")}\")";
        return TryRunDialogProcess("osascript", ["-e", script], out string? selected) ? selected : null;
    }

    private static bool TryRunDialogProcess(string executable, IReadOnlyList<string> args, out string? result)
    {
        result = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = executable,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc == null) return false;

            string output = proc.StandardOutput.ReadToEnd().Trim();
            proc.WaitForExit();
            if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
            {
                result = output;
            }
            return true; // Executable was found and ran (even if user clicked Cancel)
        }
        catch
        {
            return false; // Executable not installed; allow caller to try fallback
        }
    }

    private static List<(string Name, string Patterns)> ParseWinFilter(string winFilter)
    {
        var list = new List<(string, string)>();
        string[] parts = winFilter.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 1 < parts.Length; i += 2)
        {
            list.Add((parts[i], parts[i + 1]));
        }
        return list;
    }

    private static string ExpandCaseInsensitiveGlobs(string semicolonPatterns)
    {
        var tokens = new List<string>();
        foreach (string raw in semicolonPatterns.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string p = raw.Trim();
            if (p == "*.*")
            {
                tokens.Add("*");
                continue;
            }
            tokens.Add(p.ToLowerInvariant());
            string upper = p.ToUpperInvariant();
            if (!string.Equals(upper, p.ToLowerInvariant(), StringComparison.Ordinal))
                tokens.Add(upper);
        }
        return string.Join(' ', tokens.Distinct(StringComparer.Ordinal));
    }

    private static string? EnsureExtension(string? path, string defaultExt)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(defaultExt)) return path;
        if (string.IsNullOrEmpty(Path.GetExtension(path)))
            return $"{path}.{defaultExt.TrimStart('.')}";
        return path;
    }
}
