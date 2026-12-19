using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Bazaq.Helpers;
using Bazaq.Models;
using Size = System.Windows.Size;

namespace Bazaq.UI;

public class VirtualizingTilePanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty TileWidthProperty =
        DependencyProperty.Register(nameof(TileWidth), typeof(double), typeof(VirtualizingTilePanel),
            new FrameworkPropertyMetadata(176.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty TileHeightProperty =
        DependencyProperty.Register(nameof(TileHeight), typeof(double), typeof(VirtualizingTilePanel),
            new FrameworkPropertyMetadata(136.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double TileWidth
    {
        get => (double)GetValue(TileWidthProperty);
        set => SetValue(TileWidthProperty, value);
    }

    public double TileHeight
    {
        get => (double)GetValue(TileHeightProperty);
        set => SetValue(TileHeightProperty, value);
    }

    private Size _extent = new(0, 0);
    private Size _viewport = new(0, 0);
    private System.Windows.Point _offset = new(0, 0);
    private int _firstVisibleIndex;
    private int _lastCols = -1;
    private int _lastFirstIdx = -1;
    private int _lastLastIdx = -1;
    private int _lastKeepMinIdx = -1;
    private int _lastKeepMaxIdx = -1;
    private double _lastTileWidth = -1;
    private double _lastTileHeight = -1;
    private bool _layoutDirty = true;
    private int _lastPrefetchStart = -1;
    private int _lastPrefetchEnd = -1;

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; } = true;
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    private int GetColumns(double availableWidth)
    {
        if (double.IsInfinity(availableWidth) || availableWidth <= 0)
            return 4;
        return Math.Max(1, (int)Math.Floor(availableWidth / TileWidth));
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        _layoutDirty = true;
        _lastFirstIdx = -1;
        _lastLastIdx = -1;
        _lastKeepMinIdx = -1;
        _lastKeepMaxIdx = -1;
        _lastPrefetchStart = -1;
        _lastPrefetchEnd = -1;

        if (args.Action == NotifyCollectionChangedAction.Reset ||
            args.Action == NotifyCollectionChangedAction.Remove ||
            args.Action == NotifyCollectionChangedAction.Replace)
        {
            RemoveInternalChildRange(0, InternalChildren.Count);
            if (args.Action == NotifyCollectionChangedAction.Reset)
                _offset = new System.Windows.Point(0, 0);
        }
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var itemsControl = ItemsControl.GetItemsOwner(this);
        int itemCount = itemsControl?.Items.Count ?? 0;

        double w = double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
        double h = double.IsInfinity(availableSize.Height) ? 500 : availableSize.Height;
        int cols = GetColumns(w);
        int totalRows = itemCount == 0 ? 0 : (int)Math.Ceiling((double)itemCount / cols);

        Size prevViewport = _viewport;
        Size prevExtent = _extent;
        double prevOffsetY = _offset.Y;

        _viewport = new Size(w, h);
        _extent = new Size(cols * TileWidth, totalRows * TileHeight);

        double maxOffsetY = Math.Max(0, _extent.Height - _viewport.Height);
        if (_offset.Y > maxOffsetY)
            _offset = new System.Windows.Point(_offset.X, maxOffsetY);

        if (prevViewport != _viewport || prevExtent != _extent || Math.Abs(_offset.Y - prevOffsetY) > 0.1)
            ScrollOwner?.InvalidateScrollInfo();

        if (itemCount == 0)
        {
            CleanUpItems(0, -1);
            _lastFirstIdx = -1;
            _lastLastIdx = -1;
            _lastKeepMinIdx = -1;
            _lastKeepMaxIdx = -1;
            _layoutDirty = false;
            return new Size(w, 0);
        }

        int firstVisibleRow = Math.Max(0, (int)Math.Floor(_offset.Y / TileHeight));
        int lastVisibleRow = Math.Min(totalRows - 1, (int)Math.Floor((_offset.Y + _viewport.Height) / TileHeight));
        int firstRow = firstVisibleRow;
        int lastRow = Math.Min(totalRows - 1, lastVisibleRow + 1);
        int keepFirstRow = Math.Max(0, firstVisibleRow - 2);
        int keepLastRow = Math.Min(totalRows - 1, lastVisibleRow + 2);

        int firstIdx = Math.Clamp(firstRow * cols, 0, itemCount - 1);
        int lastIdx = Math.Clamp((lastRow + 1) * cols - 1, firstIdx, itemCount - 1);
        int keepMinIdx = Math.Clamp(keepFirstRow * cols, 0, itemCount - 1);
        int keepMaxIdx = Math.Clamp((keepLastRow + 1) * cols - 1, keepMinIdx, itemCount - 1);

        _firstVisibleIndex = firstIdx;

        // Prefetch icons a couple rows ahead for instant arrival without starving visible tiles
        if (itemsControl is not null)
        {
            int pfStart = Math.Clamp(Math.Max(0, firstVisibleRow - 1) * cols, 0, itemCount - 1);
            int pfEnd = Math.Clamp((Math.Min(totalRows - 1, lastVisibleRow + 3) + 1) * cols - 1, pfStart, itemCount - 1);
            if (pfStart != _lastPrefetchStart || pfEnd != _lastPrefetchEnd)
            {
                _lastPrefetchStart = pfStart;
                _lastPrefetchEnd = pfEnd;
                double scaleX = VisualTreeHelper.GetDpi(this).DpiScaleX;
                int targetPx = Math.Clamp((int)Math.Round(48.0 * (scaleX > 0.1 ? scaleX : 1.0)), 32, 192);
                var items = itemsControl.Items;
                var keys = new List<(string Key, bool IsDirectory)>(Math.Min(32, pfEnd - pfStart + 1));
                for (int idx = pfStart; idx <= pfEnd; idx++)
                {
                    if (items[idx] is FileEntry fe)
                        keys.Add((ShellIconHelper.GetIconKey(fe.Name, fe.IsDirectory), fe.IsDirectory));
                }
                if (keys.Count > 0)
                    ShellIconHelper.PrefetchKeys(keys, large: true, targetPx: targetPx);
            }
        }

        // Access InternalChildren before ItemContainerGenerator per WPF contract
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        if (generator is null)
            return new Size(w, h);

        var childConstraint = new Size(TileWidth, TileHeight);
        bool tileSizeChanged = Math.Abs(_lastTileWidth - TileWidth) > 0.01 || Math.Abs(_lastTileHeight - TileHeight) > 0.01;

        if (!_layoutDirty && !tileSizeChanged && cols == _lastCols && firstIdx == _lastFirstIdx && lastIdx == _lastLastIdx)
        {
            for (int i = 0; i < children.Count; i++)
            {
                if (!children[i].IsMeasureValid)
                    children[i].Measure(childConstraint);
            }
            return new Size(w, h);
        }

        if (_layoutDirty || keepMinIdx != _lastKeepMinIdx || keepMaxIdx != _lastKeepMaxIdx)
        {
            CleanUpItems(keepMinIdx, keepMaxIdx);
            _lastKeepMinIdx = keepMinIdx;
            _lastKeepMaxIdx = keepMaxIdx;
        }

        GeneratorPosition startPos = generator.GeneratorPositionFromIndex(firstIdx);
        int childIndex = startPos.Offset == 0 ? startPos.Index : startPos.Index + 1;

        using (generator.StartAt(startPos, GeneratorDirection.Forward, true))
        {
            for (int itemIdx = firstIdx; itemIdx <= lastIdx; itemIdx++, childIndex++)
            {
                if (generator.GenerateNext(out bool newlyRealized) is UIElement child)
                {
                    // CRITICAL: Recycled containers from IRecyclingItemContainerGenerator return newlyRealized=false
                    // with VisualParent==null, so we must attach & PrepareItemContainer whenever detached!
                    bool attachedHere = VisualTreeHelper.GetParent(child) == this;
                    if (newlyRealized || !attachedHere)
                    {
                        if (childIndex >= children.Count)
                            AddInternalChild(child);
                        else
                            InsertInternalChild(childIndex, child);

                        generator.PrepareItemContainer(child);
                    }

                    if (newlyRealized || !attachedHere || tileSizeChanged || !child.IsMeasureValid)
                        child.Measure(childConstraint);
                }
            }
        }

        _lastCols = cols;
        _lastFirstIdx = firstIdx;
        _lastLastIdx = lastIdx;
        _lastTileWidth = TileWidth;
        _lastTileHeight = TileHeight;
        _layoutDirty = false;
        return new Size(w, h);
    }

    private void CleanUpItems(int minDesiredGenerated, int maxDesiredGenerated)
    {
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        if (generator is null) return;

        var recycler = generator as IRecyclingItemContainerGenerator;
        for (int i = children.Count - 1; i >= 0; i--)
        {
            var childGenPos = new GeneratorPosition(i, 0);
            int itemIndex = generator.IndexFromGeneratorPosition(childGenPos);
            if (itemIndex >= 0 && (itemIndex < minDesiredGenerated || itemIndex > maxDesiredGenerated))
            {
                if (recycler is not null)
                    recycler.Recycle(childGenPos, 1);
                else
                    generator.Remove(childGenPos, 1);

                RemoveInternalChildRange(i, 1);
            }
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int cols = GetColumns(finalSize.Width);
        double slack = Math.Max(0, finalSize.Width - cols * TileWidth);
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        double startX = Math.Round(slack * 0.5 * scaleX) / scaleX;
        double offsetY = Math.Round(_offset.Y * scaleY) / scaleY;

        var children = InternalChildren;
        var generator = ItemContainerGenerator;

        for (int i = 0; i < children.Count; i++)
        {
            int itemIndex = generator is not null
                ? generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0))
                : _firstVisibleIndex + i;
            if (itemIndex < 0) itemIndex = _firstVisibleIndex + i;

            int row = itemIndex / cols;
            int col = itemIndex % cols;
            double x = startX + col * TileWidth;
            double y = row * TileHeight - offsetY;
            children[i].Arrange(new Rect(x, y, TileWidth, TileHeight));
        }

        return finalSize;
    }

    protected override void BringIndexIntoView(int index)
    {
        if (index < 0) return;
        int cols = GetColumns(_viewport.Width > 0 ? _viewport.Width : 800);
        int row = index / cols;
        double top = row * TileHeight;
        double bottom = top + TileHeight;

        if (top < _offset.Y)
            SetVerticalOffset(top);
        else if (bottom > _offset.Y + _viewport.Height)
            SetVerticalOffset(bottom - _viewport.Height);
    }

    public void LineUp() => SetVerticalOffset(_offset.Y - 40);
    public void LineDown() => SetVerticalOffset(_offset.Y + 40);
    public void LineLeft() { }
    public void LineRight() { }

    public void PageUp() => SetVerticalOffset(_offset.Y - Math.Max(TileHeight, _viewport.Height * 0.85));
    public void PageDown() => SetVerticalOffset(_offset.Y + Math.Max(TileHeight, _viewport.Height * 0.85));
    public void PageLeft() { }
    public void PageRight() { }

    public void MouseWheelUp() => SetVerticalOffset(_offset.Y - 54);
    public void MouseWheelDown() => SetVerticalOffset(_offset.Y + 54);
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }

    public void SetHorizontalOffset(double offset) { }

    public void SetVerticalOffset(double offset)
    {
        double maxOffset = Math.Max(0, _extent.Height - _viewport.Height);
        double clamped = Math.Clamp(offset, 0, maxOffset);
        if (Math.Abs(clamped - _offset.Y) > 0.1)
        {
            _offset = new System.Windows.Point(_offset.X, clamped);
            InvalidateMeasure();
            ScrollOwner?.InvalidateScrollInfo();
        }
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual is DependencyObject dep)
        {
            var generator = ItemContainerGenerator;
            var itemsControl = ItemsControl.GetItemsOwner(this);
            if (generator is not null && itemsControl is not null)
            {
                int idx = itemsControl.ItemContainerGenerator.IndexFromContainer(dep);
                if (idx >= 0)
                    BringIndexIntoView(idx);
            }
        }
        return rectangle;
    }
}
