using CryptPouch.App.Services;
using Microsoft.AspNetCore.Components;

namespace CryptPouch.App.Components
{
    /// <summary>
    /// Re-renders when shared state changes (language, clipboard flags, defaults),
    /// so every page and the sidebar follow a single click without a reload.
    /// </summary>
    public abstract class LocalizedPage : ComponentBase, IDisposable
    {
        private bool _disposed;

        protected override void OnInitialized()
        {
            AppState.Changed += OnStateChanged;
        }

        private void OnStateChanged()
        {
            if (_disposed)
                return;
            try
            {
                _ = InvokeAsync(StateHasChanged);
            }
            catch
            {
                // A page that is tearing down must not break the notification
                // chain for the pages that are still mounted.
            }
        }

        public virtual void Dispose()
        {
            _disposed = true;
            AppState.Changed -= OnStateChanged;
        }
    }
}
