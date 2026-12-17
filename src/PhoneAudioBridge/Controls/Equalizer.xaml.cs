using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace PhoneAudioBridge.Controls;

/// <summary>
/// A five-bar "now listening" equalizer. It animates only while audio is
/// actually running, so an idle window does no per-frame UI work.
/// </summary>
public sealed partial class Equalizer : UserControl
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(Equalizer), new PropertyMetadata(false, OnIsActiveChanged));

    private Storyboard? _storyboard;
    private ScaleTransform[]? _scales;

    public Equalizer()
    {
        InitializeComponent();
        _scales = [Scale0, Scale1, Scale2, Scale3, Scale4];
        Loaded += (_, _) => ApplyState();
        Unloaded += (_, _) => StopAnimation();
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    private static void OnIsActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((Equalizer)d).ApplyState();
    }

    private void ApplyState()
    {
        if (_scales is null)
        {
            return;
        }

        if (IsActive && IsLoaded)
        {
            StartAnimation();
        }
        else
        {
            StopAnimation();
        }
    }

    private void StartAnimation()
    {
        if (_storyboard is not null || _scales is null)
        {
            return;
        }

        Opacity = 1;
        var durations = new[] { 0.62, 0.46, 0.72, 0.54, 0.66 };
        var lows = new[] { 0.26, 0.4, 0.32, 0.44, 0.28 };
        var highs = new[] { 0.64, 0.98, 1.0, 0.92, 0.7 };
        var storyboard = new Storyboard();

        for (var i = 0; i < _scales.Length; i++)
        {
            var animation = new DoubleAnimation
            {
                From = lows[i],
                To = highs[i],
                Duration = new Duration(TimeSpan.FromSeconds(durations[i])),
                BeginTime = TimeSpan.FromMilliseconds(i * 70),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EnableDependentAnimation = true,
            };
            Storyboard.SetTarget(animation, _scales[i]);
            Storyboard.SetTargetProperty(animation, nameof(ScaleTransform.ScaleY));
            storyboard.Children.Add(animation);
        }

        _storyboard = storyboard;
        _storyboard.Begin();
    }

    private void StopAnimation()
    {
        _storyboard?.Stop();
        _storyboard = null;
        if (_scales is null)
        {
            return;
        }

        var rest = new[] { 0.28, 0.56, 0.86, 0.56, 0.28 };
        for (var i = 0; i < _scales.Length; i++)
        {
            _scales[i].ScaleY = rest[i];
        }

        Opacity = 0.6;
    }
}
