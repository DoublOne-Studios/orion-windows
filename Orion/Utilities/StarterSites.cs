namespace Orion
{
    /// <summary>
    /// Starter favourites shown on the start page and in the sidebar while a
    /// profile has no favourites of its own yet (no bookmarks-bar sites and no
    /// browsing history). The single source for both places.
    /// </summary>
    public static class StarterSites
    {
        public static readonly (string Title, string Url)[] All =
        [
            ("DoublOne", "https://doubl.one/"),
            ("GitHub", "https://github.com/DoublOne-Studios/orion-windows"),
            ("Paperman", "https://paperman.cc/"),
            ("LeedPDF", "https://leedpdf.com/"),
            ("Glucose", "https://glucose.media/"),
            ("DoublShot", "https://doublshot.com/"),
        ];
    }
}
