using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace NotchIsland.Core;

// A cover blurred once into a plain bitmap. A live blur effect is drawn again on every frame that anything over it
// moves, and the notch is a see-through window that is redrawn whole each time, so a playing visualizer or progress
// bar on top of a live blur kept a core a fifth busy. The blurred bitmap costs nothing to show again.
public static class CoverBlur
{
    // The last cover blurred at each radius: a new track blurs its cover once, and showing it again reuses it.
    static readonly Dictionary<(double, int), (ImageSource Cover, ImageSource Blurred)> Last = new();

    // size is about the width the image is laid out at, so the radius reads the same as the live blur did.
    public static ImageSource Of(ImageSource cover, double radius, int size)
    {
        if (cover == null)
            return null;
        if (Last.TryGetValue((radius, size), out var last) && ReferenceEquals(last.Cover, cover))
            return last.Blurred;

        ImageSource blurred;
        try
        {
            var image = new Image
            {
                Source = cover,
                Stretch = Stretch.UniformToFill,
                Width = size,
                Height = size,
                Effect = new BlurEffect { Radius = radius, KernelType = KernelType.Gaussian },
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            image.Measure(new Size(size, size));
            image.Arrange(new Rect(0, 0, size, size));
            var target = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            target.Render(image);
            target.Freeze();
            blurred = target;
        }
        catch
        {
            // The cover could not be drawn: show nothing rather than an unblurred cover.
            blurred = null;
        }
        Last[(radius, size)] = (cover, blurred);
        return blurred;
    }
}
