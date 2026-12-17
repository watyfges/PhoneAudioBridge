using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace PhoneAudioBridge.Controls;

public enum PillTone
{
    Idle,
    Active,
    Success,
    Warning,
    Danger,
}

/// <summary>A small dot + label badge used for connection and component state.</summary>
public sealed partial class StatusPill : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StatusPill), new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(PillTone), typeof(StatusPill), new PropertyMetadata(PillTone.Idle, OnToneChanged));

    public StatusPill()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyTone();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public PillTone Tone
    {
        get => (PillTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StatusPill)d).TextLabel.Text = e.NewValue as string ?? string.Empty;
    }

    private static void OnToneChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StatusPill)d).ApplyTone();
    }

    private void ApplyTone()
    {
        if (TextLabel is null || Pill is null || Dot is null)
        {
            return;
        }

        var (backgroundKey, foregroundKey, dotKey, labelKey) = Tone switch
        {
            PillTone.Active => ("BrandAccentSubtleBrush", "BrandAccentBrush", "BrandAccentBrush", "BrandAccentBrush"),
            PillTone.Success => ("SuccessSoftBrush", "SuccessBrush", "SuccessBrush", "SuccessBrush"),
            PillTone.Warning => ("WarningSoftBrush", "WarningBrush", "WarningBrush", "WarningBrush"),
            PillTone.Danger => ("DangerSoftBrush", "DangerBrush", "DangerBrush", "DangerBrush"),
            _ => ("SubtlePanelBrush", "TextFillColorSecondaryBrush", "IdleBrush", "TextFillColorSecondaryBrush"),
        };

        if (GetBrush(backgroundKey) is { } background)
        {
            Pill.Background = background;
        }

        if (GetBrush(dotKey) is { } dot)
        {
            Dot.Fill = dot;
        }

        if (GetBrush(labelKey) is { } label)
        {
            TextLabel.Foreground = label;
        }
        else if (GetBrush(foregroundKey) is { } fallback)
        {
            TextLabel.Foreground = fallback;
        }
    }

    private static Brush? GetBrush(string key)
    {
        try
        {
            return Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;
        }
        catch
        {
            return null;
        }
    }
}
