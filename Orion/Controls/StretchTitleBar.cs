using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Orion
{
    /// <summary>A TitleBar whose content always fills the room between the headers.</summary>
    public class StretchTitleBar : TitleBar
    {
        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (GetTemplateChild("PART_ContentPresenter") is ContentPresenter cp)
                cp.HorizontalAlignment = HorizontalAlignment.Stretch;

            // TitleBar goes "compact" once its content fills it, as a full row
            // of tabs does, and then shrinks the content to what it needs. The
            // tabs take their width from that room, so they would never grow back.
            if (GetTemplateChild("Compact") is VisualState compact)
                compact.Setters.Clear();
        }
    }
}
