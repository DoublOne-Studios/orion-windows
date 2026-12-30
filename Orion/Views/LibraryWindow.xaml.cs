using Microsoft.UI.Xaml;

namespace Orion
{
    /// <summary>
    /// Thin shell window for the Library. All UI lives in LibraryWindowContent (UserControl).
    /// </summary>
    public sealed partial class LibraryWindow : Window
    {
        private static LibraryWindow? _instance;

        public LibraryWindow()
        {
            InitializeComponent();
            Title = "Library";
            Utils.ResizeWindow(this, 900, 600);

            LibraryContent.ParentWindow = this;
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(LibraryContent.TitleBarElement);
            Utils.SetOrionWindowIcon(this);
        }

        internal static void CloseIfOpen()
        {
            _instance?.Close();
            _instance = null;
        }

        /// <summary>Call after saved passwords are deleted elsewhere: an open Library still holds them.</summary>
        internal static void ReloadPasswordsIfOpen() => _instance?.LibraryContent.ReloadPasswords();

        public static void ShowHistory(string? category = null, long profileId = 0)
        {
            if (_instance == null)
            {
                _instance = new LibraryWindow();
                _instance.Closed += (s, e) => _instance = null;
            }

            _instance.LibraryContent.ProfileId = profileId;
            _instance.LibraryContent.LoadData(category);
            _instance.Activate();
        }
    }
}
