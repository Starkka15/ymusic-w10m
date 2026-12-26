// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using Newtonsoft.Json.Linq;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace YMusic.W10M.Views
{
    /// <summary>A playlist, album, artist or channel: whatever an item's app link opens.</summary>
    public sealed partial class BrowsePage : Page
    {
        public BrowsePage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            Feed.TitleFound += title => TitleText.Text = title;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            if (e.NavigationMode == NavigationMode.Back) return;
            var target = (BrowseTarget)e.Parameter;
            TitleText.Text = target.Title ?? "";
            Feed.Load(CommandFor(target.Url), new JObject { ["url"] = target.Url });
        }

        // App links name their own engine command by path.
        private static string CommandFor(string url)
        {
            if (url.StartsWith("/ytmusic/browse")) return "ytmusic/browse";
            if (url.StartsWith("/playlist")) return "yt/playlist";
            return "yt/channel";
        }
    }
}
