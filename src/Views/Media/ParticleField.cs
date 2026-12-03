using System.Windows.Controls;
using System.Windows.Media;

namespace NotchIsland.Views.Media;

// STUB: replaced by the media module. Soft particles drifting in the cover's colours, behind the media card; the
// Customise screen shows a small preview.
public sealed class ParticleField : Canvas
{
    // amount: few | normal | many; speed: calm | normal | lively.
    public void SetLook(string amount, string speed) { }
    public void SetColors(Color[] colors) { }
    public bool IsRunning { get; set; }
}
