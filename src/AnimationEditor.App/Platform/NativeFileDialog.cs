using System.Runtime.InteropServices;

namespace AnimationEditor.App.Platform;

/// <summary>
/// Zero-dependency native Windows Open/Save file dialogs via comdlg32.dll.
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
        if (!OperatingSystem.IsWindows()) return null;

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

    public static string? SaveFile(string title, string filter, string defaultExt, string defaultFileName = "", string? initialDir = null)
    {
        if (!OperatingSystem.IsWindows()) return null;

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
}
