using Cache.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;

namespace Cache.App;

/// <summary>The keyboard, the mouse wheel, and dragging things in and out.</summary>
public sealed partial class PanelWindow
{
    // MARK: - Keyboard

    private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool control = IsDown(VirtualKey.Control), shift = IsDown(VirtualKey.Shift), alt = IsDown(VirtualKey.Menu);
        if (e.Key == VirtualKey.Control) SetHints(true);
        if (alt) return;
        e.Handled = control ? HandleShortcut(e.Key, shift) : HandleKey(e.Key, shift);
    }

    private void OnPreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Control) SetHints(false);
    }

    private bool HandleKey(VirtualKey key, bool shift)
    {
        if (key == VirtualKey.Escape)
        {
            // Backs out one layer at a time.
            if (HasPreview) HidePreview();
            else if (_isNaming) { _isNaming = false; Refresh(); Search.Focus(FocusState.Programmatic); }
            else if (Search.Text.Length > 0) Search.Text = string.Empty;
            else Close(giveBackFocus: true);
            return true;
        }
        if (_isNaming || shift) return false;

        // A button reached with the keyboard keeps Enter and Space for itself.
        var isOnButton = FocusManager.GetFocusedElement(Root.XamlRoot) is Button;
        switch (key)
        {
            case VirtualKey.Enter when !isOnButton:
                if ((_selected ?? _shown.FirstOrDefault()) is { } item) Choose(item);
                return true;
            case VirtualKey.Left or VirtualKey.Up:
                Move(-1);
                return true;
            case VirtualKey.Right or VirtualKey.Down:
                Move(1);
                return true;
            case VirtualKey.Home when Search.Text.Length == 0:
                Select(_shown.FirstOrDefault());
                return true;
            case VirtualKey.End when Search.Text.Length == 0:
                Select(_shown.LastOrDefault());
                return true;
            case VirtualKey.Space when !isOnButton && Search.Text.Length == 0 && _selected is not null:
                if (HasPreview) HidePreview();
                else Look(_selected);
                return true;
            case VirtualKey.Delete when _selected is not null:
                Delete(_selected);
                return true;
            case VirtualKey.Tab when ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), Search) && _services.Settings.Current.ShowsDownloads:
                Switch(OnDownloads ? Shelf.Clipboard : Shelf.Downloads);
                return true;
            default:
                return false;
        }
    }

    private bool HandleShortcut(VirtualKey key, bool shift)
    {
        const VirtualKey Comma = (VirtualKey)0xBC;
        if (shift || _isNaming) return false;
        switch (key)
        {
            case >= VirtualKey.Number1 and <= VirtualKey.Number9:
                CopyNumber(key - VirtualKey.Number1);
                return true;
            case >= VirtualKey.NumberPad1 and <= VirtualKey.NumberPad9:
                CopyNumber(key - VirtualKey.NumberPad1);
                return true;
            case VirtualKey.F:
                Search.Focus(FocusState.Programmatic);
                Search.SelectAll();
                return true;
            case VirtualKey.Z when _removed.Count > 0:
                Undo();
                return true;
            case VirtualKey.C when _selected is Clip clip && Search.SelectionLength == 0:
                Choose(clip);
                return true;
            case VirtualKey.S when _selected is Clip starred:
                ToggleStar(starred);
                return true;
            case Comma:
                OpenSettings();
                return true;
            default:
                return false;
        }
    }

    private void CopyNumber(int index)
    {
        if (index < _shown.Count) Choose(_shown[index]);
    }

    private void SetHints(bool on)
    {
        if (_showsHints == on) return;
        _showsHints = on;
        RenderStates();
    }

    private void Move(int step)
    {
        if (_shown.Count == 0) return;
        var at = _selected is null ? -1 : _shown.IndexOf(_selected);
        Select(_shown[at < 0 ? 0 : Math.Clamp(at + step, 0, _shown.Count - 1)]);
    }

    private void Select(object? item)
    {
        if (item is null) return;
        _selected = item;
        RenderStates();
        const double Step = Card.CardWidth + 10;
        var left = 16 + (_shown.IndexOf(item) * Step);
        // In the middle when there is room, so there is always something to see on both sides.
        ScrollTo(left - ((Strip.ViewportWidth - Card.CardWidth) / 2));
        if (HasPreview && item is Clip clip) ShowPreview(clip);
    }

    private void SelectNeighbour()
    {
        var at = _selected is null ? -1 : _shown.IndexOf(_selected);
        _selected = at < 0 ? null : at + 1 < _shown.Count ? _shown[at + 1] : at > 0 ? _shown[at - 1] : null;
    }

    private void TakeFocusWithoutSearch()
    {
        Activate();
        Native.SetForegroundWindow(_hwnd);
    }

    // MARK: - Scrolling

    private double _scrollTarget;
    private DateTimeOffset _scrolledAt;

    /// <summary>A mouse wheel only goes up and down; the strip goes sideways.</summary>
    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var scroller = (ScrollViewer)sender;
        var wheel = e.GetCurrentPoint(scroller).Properties;
        var delta = wheel.IsHorizontalMouseWheel ? wheel.MouseWheelDelta : -wheel.MouseWheelDelta;
        // Quick turns add up instead of each starting again from where the last one had got to.
        var from = DateTimeOffset.Now - _scrolledAt < TimeSpan.FromMilliseconds(250) ? _scrollTarget : scroller.HorizontalOffset;
        ScrollTo(from + (delta * 1.4), scroller);
        e.Handled = true;
    }

    private void ScrollTo(double offset, ScrollViewer? scroller = null)
    {
        scroller ??= Strip;
        _scrollTarget = Math.Clamp(offset, 0, Math.Max(0, scroller.ExtentWidth - scroller.ViewportWidth));
        _scrolledAt = DateTimeOffset.Now;
        scroller.ChangeView(_scrollTarget, null, null, disableAnimation: !_system.AnimationsEnabled);
    }

    // MARK: - Dragging out

    /// <summary>A picture goes out as a file with its real name, a file as itself, and words as words. Always a copy.</summary>
    internal async Task<bool> FillDragAsync(object item, DragStartingEventArgs e)
    {
        var paths = item switch
        {
            DownloadRecord record => new[] { record.Path },
            Clip { Kind: ClipKind.File } clip => clip.FilePaths,
            Clip { Kind: ClipKind.Image } clip when FolderPath(clip) is { } path => new[] { path },
            _ => (IReadOnlyList<string>)Array.Empty<string>(),
        };
        _isDragging = true;
        try
        {
            if (paths.Count > 0)
            {
                var files = new List<IStorageItem>();
                foreach (var path in paths)
                {
                    if (File.Exists(path)) files.Add(await StorageFile.GetFileFromPathAsync(path));
                    else if (Directory.Exists(path)) files.Add(await StorageFolder.GetFolderFromPathAsync(path));
                }
                if (files.Count == 0) { _isDragging = false; return false; }
                e.Data.SetStorageItems(files, readOnly: true);
            }
            else if (item is Clip clip)
            {
                e.Data.SetText(_services.Store.FullText(clip));
                if (clip.Link is { } link) e.Data.SetWebLink(link);
            }
            e.Data.RequestedOperation = DataPackageOperation.Copy;
            e.AllowedOperations = DataPackageOperation.Copy;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            _isDragging = false;
            return false;
        }
    }

    internal void DragEnded()
    {
        _isDragging = false;
        if (!PointerIsInside()) Close(giveBackFocus: false);
    }

    // MARK: - Dropping in

    private void OnDragOver(object sender, DragEventArgs e)
    {
        // The Downloads shelf isn't the clipboard, and a card dropped back on the panel isn't new.
        var isWelcome = !_isDragging && !OnDownloads
            && (e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains(StandardDataFormats.Text));
        e.AcceptedOperation = isWelcome ? DataPackageOperation.Copy : DataPackageOperation.None;
        if (isWelcome) e.DragUIOverride.Caption = "Keep in Cache";
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (_isDragging || OnDownloads) return;
        var deferral = e.GetDeferral();
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                await _services.Capture.FileDroppedFilesAsync(items.Select(i => i.Path).Where(p => p.Length > 0).ToList());
            }
            else if (e.DataView.Contains(StandardDataFormats.Text))
            {
                _services.Capture.FileDroppedText(await e.DataView.GetTextAsync());
            }
        }
        catch (Exception error) when (error is IOException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Cache: the drop could not be read — {error.Message}");
        }
        finally { deferral.Complete(); }
    }
}
