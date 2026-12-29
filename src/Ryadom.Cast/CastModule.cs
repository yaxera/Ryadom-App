using System.Windows;

namespace Ryadom.Cast;

/// <summary>
/// Entry point loaded by the main application via reflection. The module is
/// downloaded separately, so the main app works without it.
/// </summary>
public static class CastModule
{
    private static CastWindow? _window;

    public static void Show(Window owner, string targetsFile, string? preferredTargetId = null)
    {
        if (_window is { IsLoaded: true } existing)
        {
            existing.ReloadNow();
            if (preferredTargetId is not null)
            {
                existing.SelectTarget(preferredTargetId);
            }

            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }

            existing.Activate();
            return;
        }

        var window = new CastWindow(targetsFile, preferredTargetId) { Owner = owner };
        try
        {
            window.Icon = owner.Icon;
        }
        catch
        {
        }

        _window = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, window))
            {
                _window = null;
            }
        };
        window.Show();
    }
}
