using Microsoft.UI.Xaml.Media;

namespace Orion
{
    /// <summary>
    /// Glyph codepoints for the bundled Phosphor Icons fonts
    /// (Assets/Fonts/Phosphor.ttf and Assets/Fonts/Phosphor-Fill.ttf, MIT license).
    /// Regular and Fill share the same codepoints.
    /// </summary>
    public static class PhosphorIcons
    {
        public const string FontFamilyUri = "ms-appx:///Assets/Fonts/Phosphor.ttf#Phosphor";
        public const string FillFontFamilyUri = "ms-appx:///Assets/Fonts/Phosphor-Fill.ttf#Phosphor-Fill";

        public static FontFamily RegularFont => new(FontFamilyUri);
        public static FontFamily FillFont => new(FillFontFamilyUri);

        // Chrome & navigation
        public const string Sidebar = "\uEAB6";
        public const string SidebarSimple = "\uEC24";
        public const string ArrowLeft = "\uE058";
        public const string ArrowRight = "\uE06C";
        public const string ArrowClockwise = "\uE036";
        public const string ArrowsClockwise = "\uE094";
        public const string ArrowCounterClockwise = "\uE038";
        public const string ArrowElbowDownRight = "\uE046";
        public const string MagnifyingGlass = "\uE30C";
        public const string Lock = "\uE2FA";
        public const string LockSimple = "\uE308";
        public const string Globe = "\uE288";
        public const string GlobeSimple = "\uE28E";
        public const string Sliders = "\uE432";
        public const string SlidersHorizontal = "\uE434";
        public const string Gear = "\uE270";
        public const string GearSix = "\uE272";
        public const string Plus = "\uE3D4";
        public const string X = "\uE4F6";
        public const string Star = "\uE46A";
        public const string Link = "\uE2E2";
        public const string LinkSimple = "\uE2E6";
        public const string PuzzlePiece = "\uE596";
        public const string SquaresFour = "\uE464";
        public const string List = "\uE2F0";
        public const string DotsThree = "\uE1FE";
        public const string CaretDown = "\uE136";
        public const string CaretRight = "\uE13A";

        // Library & tabs
        public const string DownloadSimple = "\uE20C";
        public const string ClockCounterClockwise = "\uE1A0";
        public const string BookOpen = "\uE0E6";
        public const string Bookmarks = "\uE0EC";
        public const string BookmarkSimple = "\uE0EA";
        public const string Folder = "\uE24A";
        public const string FolderSimple = "\uE25A";
        public const string Browsers = "\uE0F6";
        public const string AppWindow = "\uE5DA";
        public const string Tabs = "\uE778";
        public const string Layout = "\uE6D6";
        public const string Columns = "\uE546";
        public const string PushPin = "\uE3E2";
        public const string Archive = "\uE00C";
        public const string File = "\uE230";

        // Settings & system
        public const string Palette = "\uE6C8";
        public const string PaintBrush = "\uE6F0";
        public const string Sun = "\uE472";
        public const string Moon = "\uE330";
        public const string CircleHalf = "\uE18C";
        public const string User = "\uE4C2";
        public const string Users = "\uE4D6";
        public const string Shield = "\uE40A";
        public const string ShieldCheck = "\uE40C";
        public const string Key = "\uE2D6";
        public const string Info = "\uE2CE";
        public const string Mouse = "\uE33A";
        public const string FrameCorners = "\uE626";
        public const string BoundingBox = "\uE6CE";
        public const string Cookie = "\uE6CA";
        public const string TextAa = "\uE6EE";
        public const string Gauge = "\uE628";
        public const string Rss = "\uE400";
        public const string Keyboard = "\uE2D8";
        public const string Sparkle = "\uE6A2";
        public const string Wrench = "\uE5D4";
        public const string Eye = "\uE220";
        public const string Trash = "\uE4A6";
        public const string Check = "\uE182";
        public const string Copy = "\uE1CA";
    }
}
