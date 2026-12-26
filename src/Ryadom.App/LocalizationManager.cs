using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ryadom.App;

/// <summary>
/// Applies the English dictionary to WPF controls, including templates that
/// are instantiated later and values delivered through data bindings.
/// </summary>
internal static class LocalizationManager
{
    private static readonly ConditionalWeakTable<FrameworkElement, object> Attached = new();
    private static readonly object Marker = new();
    private static readonly EventHandler TextChangedHandler = OnTextChanged;
    private static readonly EventHandler ContentChangedHandler = OnContentChanged;
    private static readonly EventHandler TitleChangedHandler = OnTitleChanged;
    private static DispatcherTimer? _timer;
    private static bool _enabled;

    public static void Enable()
    {
        if (_enabled || !Loc.IsEnglish)
        {
            return;
        }

        _enabled = true;
        var handler = new RoutedEventHandler(OnElementLoaded);
        foreach (var type in new[]
                 {
                     typeof(FrameworkElement), typeof(Window), typeof(TextBlock),
                     typeof(ContentControl), typeof(Button), typeof(CheckBox), typeof(RadioButton)
                 })
        {
            EventManager.RegisterClassHandler(type, FrameworkElement.LoadedEvent, handler, true);
        }

        // Bindings in item templates and controls changed by code (for example
        // maximize/restore captions) update after Loaded. A light UI refresh
        // guarantees those visible strings are translated without touching
        // the data or the Russian source text.
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        _timer.Tick += (_, _) =>
        {
            if (Application.Current is null)
            {
                return;
            }

            foreach (Window window in Application.Current.Windows)
            {
                if (window.IsVisible)
                {
                    ApplyTree(window);
                }
            }
        };
        _timer.Start();
    }

    private static void OnElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            if (element is Window window)
            {
                AttachTree(window);
                window.LayoutUpdated -= OnWindowLayoutUpdated;
                window.LayoutUpdated += OnWindowLayoutUpdated;
            }
            else
            {
                AttachSafe(element);
            }
        }
    }

    private static void OnWindowLayoutUpdated(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            ApplyTree(window);
        }
    }

    private static void ApplyTree(DependencyObject root)
    {
        var seen = new HashSet<DependencyObject>();
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!seen.Add(current))
            {
                continue;
            }

            if (current is FrameworkElement element)
            {
                try
                {
                    ApplyTranslations(element);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Localization refresh failed for {element.GetType().Name}: {ex.Message}");
                }
            }

            if (current is ContentControl { Content: DependencyObject content })
            {
                stack.Push(content);
            }

            try
            {
                foreach (var child in LogicalTreeHelper.GetChildren(current))
                {
                    if (child is DependencyObject dependencyObject)
                    {
                        stack.Push(dependencyObject);
                    }
                }
            }
            catch
            {
            }

            try
            {
                var count = VisualTreeHelper.GetChildrenCount(current);
                for (var i = 0; i < count; i++)
                {
                    stack.Push(VisualTreeHelper.GetChild(current, i));
                }
            }
            catch
            {
            }
        }
    }

    private static void ApplyTranslations(FrameworkElement element)
    {
        if (element is TextBlock textBlock)
        {
            LocalizeTextBlock(textBlock);
        }

        if (element is ContentControl contentControl)
        {
            LocalizeContent(contentControl);
        }

        if (element is Window window)
        {
            LocalizeTitle(window);
        }

        var tooltip = ToolTipService.GetToolTip(element);
        if (tooltip is string tooltipText)
        {
            var translatedTooltip = Loc.Translate(tooltipText);
            if (!string.Equals(translatedTooltip, tooltipText, StringComparison.Ordinal))
            {
                element.SetCurrentValue(ToolTipService.ToolTipProperty, translatedTooltip);
            }
        }

        var automationName = AutomationProperties.GetName(element);
        var translatedName = Loc.Translate(automationName);
        if (!string.Equals(translatedName, automationName, StringComparison.Ordinal))
        {
            element.SetCurrentValue(AutomationProperties.NameProperty, translatedName);
        }
    }

    private static void AttachSafe(FrameworkElement element)
    {
        try
        {
            Attach(element);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Localization attach failed for {element.GetType().Name}: {ex.Message}");
        }
    }

    private static void AttachTree(DependencyObject root)
    {
        var seen = new HashSet<DependencyObject>();
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!seen.Add(current))
            {
                continue;
            }

            if (current is FrameworkElement element)
            {
                AttachSafe(element);
            }

            if (current is ContentControl { Content: DependencyObject content })
            {
                stack.Push(content);
            }

            try
            {
                foreach (var child in LogicalTreeHelper.GetChildren(current))
                {
                    if (child is DependencyObject dependencyObject)
                    {
                        stack.Push(dependencyObject);
                    }
                }
            }
            catch
            {
            }

            try
            {
                var count = VisualTreeHelper.GetChildrenCount(current);
                for (var i = 0; i < count; i++)
                {
                    stack.Push(VisualTreeHelper.GetChild(current, i));
                }
            }
            catch
            {
            }
        }
    }

    private static void Attach(FrameworkElement element)
    {
        if (!Attached.TryAdd(element, Marker))
        {
            return;
        }

        ApplyTranslations(element);

        if (element is TextBlock textBlock)
        {
            try
            {
                DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))?
                    .AddValueChanged(textBlock, TextChangedHandler);
            }
            catch
            {
            }
        }

        if (element is ContentControl contentControl)
        {
            try
            {
                DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(ContentControl))?
                    .AddValueChanged(contentControl, ContentChangedHandler);
            }
            catch
            {
            }
        }

        if (element is Window window)
        {
            try
            {
                DependencyPropertyDescriptor.FromProperty(Window.TitleProperty, typeof(Window))?
                    .AddValueChanged(window, TitleChangedHandler);
            }
            catch
            {
            }
        }

    }

    private static void OnTextChanged(object? sender, EventArgs e)
    {
        if (sender is TextBlock textBlock)
        {
            LocalizeTextBlock(textBlock);
        }
    }

    private static void OnContentChanged(object? sender, EventArgs e)
    {
        if (sender is ContentControl contentControl)
        {
            LocalizeContent(contentControl);
        }
    }

    private static void OnTitleChanged(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            LocalizeTitle(window);
        }
    }

    private static void LocalizeTextBlock(TextBlock textBlock)
    {
        var text = textBlock.Text;
        var translated = Loc.Translate(text);
        if (!string.Equals(translated, text, StringComparison.Ordinal))
        {
            textBlock.SetCurrentValue(TextBlock.TextProperty, translated);
        }
    }

    private static void LocalizeContent(ContentControl contentControl)
    {
        if (contentControl.Content is string text)
        {
            var translated = Loc.Translate(text);
            if (!string.Equals(translated, text, StringComparison.Ordinal))
            {
                contentControl.SetCurrentValue(ContentControl.ContentProperty, translated);
            }
        }
    }

    private static void LocalizeTitle(Window window)
    {
        var text = window.Title;
        var translated = Loc.Translate(text);
        if (!string.Equals(translated, text, StringComparison.Ordinal))
        {
            window.SetCurrentValue(Window.TitleProperty, translated);
        }
    }
}
