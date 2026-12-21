using System.IO;
using System.Windows.Media.Imaging;
using QRCoder;
namespace Amr3DBridge.Core;

public static class QrMaker
{
    public static BitmapImage Make(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(10);
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = new MemoryStream(png);
        bi.EndInit();
        bi.Freeze();
        return bi;
    }
}
