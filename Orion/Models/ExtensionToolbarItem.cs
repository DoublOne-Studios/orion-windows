namespace Orion
{
    public class ExtensionToolbarItem
    {
        public string Id { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        /// <summary>The page its button opens; empty when it has none.</summary>
        public string PopupUri { get; init; } = string.Empty;
        /// <summary>Its settings page; empty when it has none (Blink only).</summary>
        public string OptionsUri { get; init; } = string.Empty;
        public byte[]? IconData { get; init; }
    }
}
