using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Typedown.Uno.Services;
using Windows.System;
using Windows.UI;

namespace Typedown.Uno.Views;

/// <summary>
/// The scratchpad (Typedown's ScratchpadWindow, the user's 33): a small window of its own with one text box for text kept
/// for a while - the same for every window and tab, its text <see cref="ScratchpadStore.Shared"/>, saved as it is typed
/// and there again after a restart. Over the other windows unless its pin is let go (Settings' ScratchpadTopmost, the
/// window manager's _NET_WM_STATE_ABOVE); where it was and its size kept (ScratchpadBounds). Esc or its key in it closes
/// it; closed, its text and place are kept and it comes back as it was. Light or dark as the app's theme (a custom
/// theme's own colours are not taken).
///
/// Unlike Typedown's it keeps the window manager's frame (its title bar drags it, its edges size it, its x closes it):
/// Typedown took the system's off for the white bands Windows 10 drew, which X11 window managers do not draw. Closed it is
/// gone rather than hidden, and built anew the next time from its text and place - nothing of it lives on in between.
/// </summary>
public sealed class ScratchpadWindow
{
    private static ScratchpadWindow? instance;

    private readonly Window window;
    private readonly Grid root;
    private readonly TextBox box;
    private readonly ToggleButton pin;
    private readonly AppSettings settings = AppSettings.Current;
    private readonly string marker = $"Typedown-Scratchpad-{Guid.NewGuid():N}";
    private readonly SolidColorBrush paper = new(), ink = new(), faint = new();
    private IntPtr handle;
    private bool closing;


    private ScratchpadWindow()
    {
        window = new Window { Title = marker };
        root = new Grid { Padding = new Thickness(6, 2, 6, 6) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid();
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var caption = new TextBlock { Text = Loc.Get("Scratchpad"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Foreground = faint };
        bar.Children.Add(caption);
        pin = new ToggleButton
        {
            Content = new SymbolIcon(Symbol.Pin) { Foreground = ink },
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 2, 0, 2),
            BorderThickness = new Thickness(0),
            IsChecked = settings.ScratchpadTopmost,
        };
        ToolTipService.SetToolTip(pin, Loc.Get("ScratchpadTopmost"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pin, Loc.Get("ScratchpadTopmost"));
        Grid.SetColumn(pin, 1);
        bar.Children.Add(pin);
        root.Children.Add(bar);
        box = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            IsSpellCheckEnabled = false,
            PlaceholderText = Loc.Get("ScratchpadPlaceholder"),
            BorderThickness = new Thickness(0),
            Text = ScratchpadStore.Shared.Text,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        Grid.SetRow(box, 1);
        root.Children.Add(box);
        root.Background = paper;
        window.Content = root;
        ApplyTheme();

        box.TextChanged += (_, _) => ScratchpadStore.Shared.SetText(box.Text, box);
        ScratchpadStore.Shared.Changed += OnStoreChanged;
        settings.PropertyChanged += OnSettingChanged;
        pin.Click += (_, _) =>
        {
            settings.ScratchpadTopmost = pin.IsChecked == true;
            X11Window.SetAbove(handle, settings.ScratchpadTopmost);
            Log.Write($"scratchpad: on top {settings.ScratchpadTopmost}");
        };
        // The keyboard in the box whenever the window comes to the front: a focus asked for before the window was on the
        // screen was lost, the window in front with no element of it taking the keys (they went nowhere).
        box.Loaded += (_, _) => TakeKeyboard();
        window.Activated += (_, e) =>
        {
            if (e.WindowActivationState != Windows.UI.Core.CoreWindowActivationState.Deactivated) TakeKeyboard();
        };
        box.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnBoxKeyDown), true);
        // Esc, or its own key (View > Scratchpad's), closes it; handled or not by the box (Esc is the box's too).
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), true);
        try
        {
            window.AppWindow.Closing += (_, _) => OnClosing();
        }
        catch (Exception ex)
        {
            Log.Write($"scratchpad: AppWindow.Closing unavailable: {ex.Message}");
        }
        window.Closed += (_, _) =>
        {
            OnClosing();
            ScratchpadStore.Shared.Changed -= OnStoreChanged;
            settings.PropertyChanged -= OnSettingChanged;
            if (instance == this) instance = null;
            Log.Write("scratchpad: closed");
        };
    }

    /// <summary>View > Scratchpad and its key: shown if closed, closed if shown.</summary>
    public static void Toggle()
    {
        if (instance != null) instance.Close();
        else ShowIt();
    }

    /// <summary>Shown and brought to the front, the end of its text in sight (Put in scratchpad: what was put in it is seen).</summary>
    public static void ShowIt()
    {
        try
        {
            if (instance != null)
            {
                instance.Front();
                Log.Write($"scratchpad: to the front ({instance.box.Text.Length} characters)");
                return;
            }
            instance = new ScratchpadWindow();
            instance.Open();
        }
        catch (Exception ex)
        {
            Log.Error("scratchpad", ex);
            instance = null;
        }
    }

    /// <summary>Closed with the app's last window (its text written; the app may end straight after).</summary>
    public static void CloseForExit()
    {
        instance?.Close();
    }

    private void Open()
    {
        window.Activate();
        Log.Write($"scratchpad: shown ({box.Text.Length} characters, on top {settings.ScratchpadTopmost})");
        _ = FindNativeAsync();
        Front();
    }

    // Where it was the last time (ScratchpadBounds: its frame's top left, its size), else on the right of the main window,
    // a third of the way down, 360 x 440. Put there through X11 once its window is found: Uno's AppWindow.MoveAndResize is
    // not implemented, and its Resize and Move were not honoured on X11 either (it came up at Uno's 1024 x 640).
    private (int X, int Y, int Width, int Height) Place()
    {
        if (settings.ScratchpadBounds is { Length: 4 } b && b[2] >= 200 && b[3] >= 150) return (b[0], b[1], b[2], b[3]);
        int width = 360, height = 440;
        try
        {
            if (App.Windows.LastOrDefault()?.AppWindow is { } main && main.Size.Width > 0)
                return (main.Position.X + Math.Max(0, main.Size.Width - width - 24), main.Position.Y + Math.Max(0, main.Size.Height / 3 - height / 3), width, height);
        }
        catch { }
        return (100, 100, width, height);
    }

    // Its X11 window, once there (a moment after it is shown): claimed by its marker title, then given its real title (in
    // UTF-8, which Uno does not publish), the app's icon and the pin's state.
    private async Task FindNativeAsync()
    {
        for (var i = 0; i < 40 && handle == IntPtr.Zero && !closing; i++)
        {
            await Task.Delay(100);
            handle = X11Window.FindByTitle(marker);
        }
        window.Title = Loc.Get("Scratchpad");
        if (handle == IntPtr.Zero) return;
        var place = Place();
        X11Window.MoveResize(handle, place.X, place.Y, place.Width, place.Height);
        X11Window.SetTitle(handle, Loc.Get("Scratchpad") + " - Typedown");
        X11Window.SetIcon(handle, System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "typedown.png"));
        X11Window.SetAbove(handle, settings.ScratchpadTopmost);
        X11Window.Activate(handle);
        await Task.Delay(200);
        TakeKeyboard();
        WatchPlace();
        Log.Write($"scratchpad: its window found, the keyboard in its box {box.FocusState != FocusState.Unfocused}");
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? placeWatch;

    // Moved or sized: its place kept within a second (Typedown saved it 600 ms after a move stopped) - not only as it
    // closes, which a process ending (a SIGTERM, the session ending) never gets to. Uno tells nothing of a move.
    private void WatchPlace()
    {
        placeWatch = window.DispatcherQueue.CreateTimer();
        placeWatch.Interval = TimeSpan.FromSeconds(1);
        placeWatch.IsRepeating = true;
        placeWatch.Tick += (_, _) => SavePlace();
        placeWatch.Start();
    }

    private void SavePlace()
    {
        if (X11Window.Bounds(handle) is not { Width: > 0, Height: > 0 } b) return;
        if (settings.ScratchpadBounds is { Length: 4 } now && now[0] == b.X && now[1] == b.Y && now[2] == b.Width && now[3] == b.Height) return;
        settings.ScratchpadBounds = new[] { b.X, b.Y, b.Width, b.Height };
    }

    private void Front()
    {
        window.Activate();
        if (handle != IntPtr.Zero) X11Window.Activate(handle);
        TakeKeyboard();
    }

    // The box given the keyboard, the caret at the end of its text (what was put in last is there).
    private void TakeKeyboard()
    {
        if (closing) return;
        box.Focus(FocusState.Programmatic);
        box.Select(box.Text.Length, 0);
    }

    private void Close()
    {
        OnClosing();
        try { window.Close(); }
        catch (Exception ex) { Log.Error("scratchpad: close", ex); }
    }

    // Its place and size kept, its text written now (not half a second later: the app may be ending).
    private void OnClosing()
    {
        if (closing) return;
        closing = true;
        try
        {
            placeWatch?.Stop();
            SavePlace();
        }
        catch (Exception ex)
        {
            Log.Write($"scratchpad: its place not read ({ex.GetType().Name})");
        }
        ScratchpadStore.Shared.SetText(box.Text, box);
        _ = ScratchpadStore.Shared.FlushAsync();
    }

    private void OnStoreChanged(object? source)
    {
        if (ReferenceEquals(source, box)) return;
        window.DispatcherQueue.TryEnqueue(() =>
        {
            var text = ScratchpadStore.Shared.Text;
            if (box.Text == text) return;
            box.Text = text;
            box.Select(text.Length, 0);
        });
    }

    private void OnSettingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        window.DispatcherQueue.TryEnqueue(() =>
        {
            switch (e.PropertyName)
            {
                case nameof(AppSettings.Theme):
                case nameof(AppSettings.CustomTheme): ApplyTheme(); break;
                // Turned off in the settings: closed (View > Scratchpad is gone too).
                case nameof(AppSettings.ScratchpadEnabled): if (!settings.ScratchpadEnabled) Close(); break;
            }
        });
    }

    // Ctrl+C or Ctrl+X in the box: what it put on the clipboard put there again with its lines ending in \n. The box's own
    // copy gives them as \r, as its Text has them, and pasted into another program the lines ran together (Uno has no
    // CopyingToClipboard to do the copy instead).
    private void OnBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.C or VirtualKey.X)) return;
        static bool Down(VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!Down(VirtualKey.Control) || Down(VirtualKey.Shift) || Down(VirtualKey.Menu)) return;
        window.DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await Task.Delay(50);
                var view = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
                if (view == null || !view.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return;
                var text = await view.GetTextAsync();
                if (string.IsNullOrEmpty(text) || !text.Contains('\r')) return;
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(ScratchpadStore.Lines(text));
                ClipboardWrite.Set(package);
            }
            catch (Exception ex)
            {
                Log.Write($"scratchpad: copy's line ends: {ex.GetType().Name} {ex.Message}");
            }
        });
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        var shortcut = settings.Shortcuts.Get(ShortcutCommand.Scratchpad).ToAccelerator();
        if (shortcut is not { } key || e.Key != key.key) return;
        var modifiers = VirtualKeyModifiers.None;
        static bool Down(VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (Down(VirtualKey.Control)) modifiers |= VirtualKeyModifiers.Control;
        if (Down(VirtualKey.Shift)) modifiers |= VirtualKeyModifiers.Shift;
        if (Down(VirtualKey.Menu)) modifiers |= VirtualKeyModifiers.Menu;
        if (modifiers != key.modifiers) return;
        e.Handled = true;
        Close();
    }

    // Light or dark as the app (a custom theme's base); System as the system's.
    private void ApplyTheme()
    {
        var dark = settings.Theme switch
        {
            AppTheme.Light => false,
            AppTheme.Dark or AppTheme.Black => true,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Dark,
        };
        root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        paper.Color = dark ? Color.FromArgb(0xFF, 0x20, 0x20, 0x20) : Color.FromArgb(0xFF, 0xFA, 0xFA, 0xFA);
        ink.Color = dark ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xE4, 0, 0, 0);
        faint.Color = Color.FromArgb(0x99, ink.Color.R, ink.Color.G, ink.Color.B);
    }
}
