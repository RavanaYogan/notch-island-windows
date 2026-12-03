using System.Windows;
using System.Windows.Controls;

namespace NotchIsland.Views.Media;

// STUB: replaced by the media module. The small animated equaliser (bars, pixels or dots). The closed pill shows
// one; the Customise screen shows previews of each style.
public sealed class EqualizerVisual : Grid
{
    // style: bars | pixels | dots; size: small | medium | large; speed: calm | normal | lively.
    public void SetLook(string style, string size, string speed) { }

    // Animates while true; rests flat while false.
    public bool IsPlaying { get; set; }
}
