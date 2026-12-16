using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

using static ToDoCal.Localization;

namespace ToDoCal;

internal static class AppIcon
{
    private static readonly Lazy<BitmapFrame> WindowFrame = new(LoadWindowFrame);

    public static BitmapFrame Window => WindowFrame.Value;

    public static Stream Open() => typeof(AppIcon).Assembly.GetManifestResourceStream("ToDoCal.ApplicationIcon.ico")
        ?? throw new InvalidOperationException(Translate("MissingAppIcon"));

    private static BitmapFrame LoadWindowFrame()
    {
        using var stream = Open();
        var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return decoder.Frames.FirstOrDefault(frame => frame.PixelWidth == 48) ?? decoder.Frames[0];
    }
}
