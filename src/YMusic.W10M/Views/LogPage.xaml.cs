// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using YMusic.W10M.Services;

namespace YMusic.W10M.Views
{
    public sealed partial class LogPage : Page
    {
        public LogPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            LogText.Text = AppLog.Snapshot();
            Scroller.UpdateLayout();
            Scroller.ChangeView(null, Scroller.ScrollableHeight, null, true);
        }
    }
}
