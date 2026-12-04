using FlarePurge.App.Localization;
using Microsoft.UI.Xaml.Controls;

namespace FlarePurge.App.Views;

public sealed partial class KillSwitchView : UserControl
{
    // Audit W-01: every line on this screen is fixed, localized text. The remote
    // status.json `message` is deliberately NOT shown: it is unsigned, and anyone
    // able to forge the document could otherwise put arbitrary instructions
    // ("paste your token at …") under FlarePurge's own "disabled" header.
    public KillSwitchView()
    {
        InitializeComponent();
        OverlineText.Text = L.S("killSwitch_overline");
        TitleText.Text = L.S("killSwitch_title");
        MessageText.Text = L.S("killSwitch_body");
    }
}
