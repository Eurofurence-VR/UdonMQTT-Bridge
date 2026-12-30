using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UdonMQTT_Bridge.Controls
{
    /// <summary>
    /// <c>{c:IconFrame Assets/mqtt_icon.ico, 16}</c>: the image of one size in an icon of the bridge.
    /// An icon used directly as image source gives its largest image, scaled down.
    /// </summary>
    [MarkupExtensionReturnType(typeof(ImageSource))]
    public class IconFrameExtension : MarkupExtension
    {
        public IconFrameExtension(string icon, int size) { Icon = icon; Size = size; }

        [ConstructorArgument("icon")] public string Icon { get; set; }
        [ConstructorArgument("size")] public int Size { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            var uri = new Uri($"pack://application:,,,/UdonMQTT-Bridge;component/{Icon}");
            return BitmapDecoder.Create(uri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad)
                .Frames.First(f => f.PixelWidth == Size);
        }
    }
}
