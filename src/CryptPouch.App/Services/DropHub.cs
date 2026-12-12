namespace CryptPouch.App.Services
{
    /// <summary>
    /// Carries file paths dropped onto the window from the platform layer to
    /// whichever page is currently open. The web layer never sees a real path
    /// (a dropped file arrives as a File object that only knows its name), so
    /// the native drop handler in MainPage pushes paths here instead.
    /// </summary>
    public sealed class DropHub
    {
        /// <summary>
        /// Second argument names the field the pointer was over ("source",
        /// "output", ...), or empty when the page has a single drop target.
        /// </summary>
        public event Action<IReadOnlyList<string>, string>? PathsDropped;

        public void Raise(IReadOnlyList<string> paths, string slot)
        {
            if (paths.Count == 0)
                return;
            PathsDropped?.Invoke(paths, slot ?? "");
        }
    }
}