using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Rodspaette.App;

// Switching groups (4.02). With the switch beside OPEN TABS on, which folds up the other groups, the group of the file
// switched to springs open in the tabs list. (Until 5.0 a coloured line under the title bar also wore the active
// group's colour; it is gone: in a group, you know you are.)
public partial class MainWindow
{
    private DocGroup? _identityGroup;

    /// <summary>Called whenever the active file or the groups may have changed: when the active file's group is a
    /// different one, it springs open.</summary>
    private void UpdateGroupIdentity()
    {
        var g = _active != null ? GroupOf(_active) : null;
        if (g == _identityGroup) return;
        _identityGroup = g;
        if (g != null) Dispatcher.InvokeAsync(() => SpringOpen(g), DispatcherPriority.Loaded);
    }

    /// <summary>The group switched to unfolds with a little spring: its box stretches open and its files drop in, one
    /// after the other.</summary>
    private void SpringOpen(DocGroup g)
    {
        if (!_s.CollapseInactive || _drag != null || g != _identityGroup) return;
        var spring = new ElasticEase { Oscillations = 1, Springiness = 6, EasingMode = EasingMode.EaseOut };
        int n = TabsList.Items.Count, k = 0;
        for (int i = 0; i < n; i++)
        {
            bool mine = TabsList.Items[i] switch
            {
                TabRow r => GroupOf(r.Tab) == g,
                PairRow p => GroupOf(p.Pair.Left) == g || GroupOf(p.Pair.Right) == g,
                _ => false,
            };
            if (!mine || TabsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement row) continue;
            var begin = TimeSpan.FromMilliseconds(45 * k++);
            var drop = new TranslateTransform(0, -12);
            row.RenderTransform = drop;
            var fade = new DoubleAnimationUsingKeyFrames();   // (hidden from the start, not only once its turn comes)
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(begin)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(begin + TimeSpan.FromMilliseconds(200))));
            row.BeginAnimation(OpacityProperty, fade);
            drop.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-12, 0, TimeSpan.FromMilliseconds(480)) { BeginTime = begin, EasingFunction = spring });
        }
        if (_boxes.TryGetValue(g, out var box))
        {
            var stretch = new ScaleTransform(1, 0.8);
            box.RenderTransformOrigin = new Point(0.5, 0);
            box.RenderTransform = stretch;
            stretch.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(520)) { EasingFunction = spring });
        }
    }
}
