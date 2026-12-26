using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZXing;
using ZXing.Common;

namespace HudHud360.App.Controls;

/// <summary>Renders QR codes and Code-128 barcodes locally with ZXing.Net.</summary>
public static class CodeImage
{
    public static BitmapSource? Render(string? text, bool qr, int width = 240, int height = 240)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 1, [EncodeHintType.CHARACTER_SET] = "UTF-8" };
            var m = new MultiFormatWriter().encode(text, qr ? BarcodeFormat.QR_CODE : BarcodeFormat.CODE_128, width, qr ? width : height, hints);
            return ToBitmap(m);
        }
        catch (Exception ex) when (ex is ArgumentException or WriterException) { System.Diagnostics.Debug.WriteLine(ex.Message); return null; }
    }

    private static BitmapSource ToBitmap(BitMatrix m)
    {
        int w = m.Width, h = m.Height, stride = w * 4;
        var px = new byte[h * stride];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var v = m[x, y] ? (byte)0 : (byte)255;
                var i = y * stride + x * 4;
                px[i] = v; px[i + 1] = v; px[i + 2] = v; px[i + 3] = 255;
            }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
        bmp.Freeze();
        return bmp;
    }
}
