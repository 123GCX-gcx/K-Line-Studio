using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace KLineStudio.Dialogs;

internal static class DialogTheme
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
                int caption = 0x00141D16; // #162214? 保持与主窗口一致的深色标题栏
                caption = 0x001F140D;     // COLORREF #0D141F
                DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
                int text = 0x00F8EFE8;    // #E8EFF8
                DwmSetWindowAttribute(hwnd, 36, ref text, sizeof(int));
            }
            catch
            {
                // 忽略旧系统不支持的情况
            }
        };
    }
}
