using System;

namespace Orion
{
    /// <summary>
    /// Raised after history entries are deleted or history is cleared, so
    /// views holding a copy (the command bar's cache) drop it.
    /// </summary>
    public static class HistoryChanged
    {
        public static event Action? Changed;
        public static void Notify() => Changed?.Invoke();
    }
}
