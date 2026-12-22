using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UdonMQTT_Bridge.Controls
{
    /// <summary>Icons from the DLLs of the running Windows. Nothing of them is part of the bridge.</summary>
    internal static class WindowsIcon
    {
        private const uint LoadAsDataAndImage = 0x22;   // LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE
        private const uint ImageIcon = 1;

        /// <summary>Icon handle for a group ID, or zero where Windows does not have the icon.
        /// The caller frees it with <see cref="Destroy"/>.</summary>
        public static IntPtr Load(string dll, int id, int size)
        {
            IntPtr module = LoadLibraryExW(Path.Combine(Environment.SystemDirectory, dll), IntPtr.Zero, LoadAsDataAndImage);
            if (module == IntPtr.Zero) return IntPtr.Zero;
            try { return LoadImageW(module, (IntPtr)id, ImageIcon, size, size, 0); }
            finally { FreeLibrary(module); }
        }

        public static void Destroy(IntPtr icon)
        {
            if (icon != IntPtr.Zero) DestroyIcon(icon);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);
        [DllImport("user32.dll")]
        private static extern IntPtr LoadImageW(IntPtr module, IntPtr name, uint type, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
    }

    /// <summary>
    /// <c>{c:WindowsIcon rasdlg.dll, 52}</c>: a 32x32 Windows icon as image source, or the bridge's
    /// own telephone where Windows does not have it.
    /// </summary>
    [MarkupExtensionReturnType(typeof(ImageSource))]
    public class WindowsIconExtension : MarkupExtension
    {
        public WindowsIconExtension(string dll, int id) { Dll = dll; Id = id; }

        [ConstructorArgument("dll")] public string Dll { get; set; }
        [ConstructorArgument("id")]  public int Id { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            IntPtr icon = WindowsIcon.Load(Dll, Id, 32);
            if (icon == IntPtr.Zero)
                return new BitmapImage(new Uri("pack://application:,,,/UdonMQTT-Bridge;component/Assets/phone.ico"));
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally { WindowsIcon.Destroy(icon); }
        }
    }
}
