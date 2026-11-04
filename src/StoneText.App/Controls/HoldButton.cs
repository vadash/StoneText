using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace StoneText.App.Controls;

/// <summary>
/// A button whose command runs only after the pointer or the keyboard holds it for
/// <see cref="HoldDuration"/>. Pressing and releasing sooner cancels, and a plain click never runs
/// the command, so an irreversible voice judgement needs a deliberate hold. Holding the left mouse
/// button, Space, or Enter starts the fill that <see cref="HoldProgress"/> reports; releasing the
/// button, leaving the control, losing keyboard focus, or becoming disabled cancels it. The hold
/// completes once per press, so a command runs at most once for one gesture.
/// </summary>
public sealed class HoldButton : Button
{
    public static readonly DependencyProperty HoldDurationProperty = DependencyProperty.Register(
        nameof(HoldDuration),
        typeof(TimeSpan),
        typeof(HoldButton),
        new PropertyMetadata(TimeSpan.FromSeconds(1)));

    public static readonly DependencyProperty HoldProgressProperty = DependencyProperty.Register(
        nameof(HoldProgress),
        typeof(double),
        typeof(HoldButton),
        new FrameworkPropertyMetadata(0d));

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();

    public HoldButton()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        _timer.Tick += (_, _) => Advance();
        IsEnabledChanged += (_, _) =>
        {
            if (!IsEnabled)
                Cancel();
        };
    }

    /// <summary>How long the press must last before the command runs. One second by default.</summary>
    public TimeSpan HoldDuration
    {
        get => (TimeSpan)GetValue(HoldDurationProperty);
        set => SetValue(HoldDurationProperty, value);
    }

    /// <summary>The committed fraction of the hold, from 0 to 1, which the template draws as a fill.</summary>
    public double HoldProgress
    {
        get => (double)GetValue(HoldProgressProperty);
        private set => SetValue(HoldProgressProperty, Math.Clamp(value, 0d, 1d));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Start();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Cancel();
        base.OnMouseLeftButtonUp(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        Cancel();
        base.OnMouseLeave(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        Cancel();
        base.OnLostKeyboardFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            // Auto-repeat after a completed hold would start a second hold and run the command
            // twice; only the first key-down of a gesture starts one.
            if (!e.IsRepeat)
                Start();
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            Cancel();
            e.Handled = true;
            return;
        }
        base.OnKeyUp(e);
    }

    /// <summary>
    /// A plain click never runs the command: only a completed hold does. The base click also runs
    /// the command and raises <see cref="ButtonBase.Click"/>, so this override deliberately does
    /// neither.
    /// </summary>
    protected override void OnClick()
    {
    }

    private void Start()
    {
        if (_timer.IsEnabled || !IsEnabled)
            return;
        if (HoldDuration <= TimeSpan.Zero)
        {
            Complete();
            return;
        }
        HoldProgress = 0;
        _clock.Restart();
        _timer.Start();
    }

    private void Advance()
    {
        double fraction = _clock.Elapsed.TotalMilliseconds / HoldDuration.TotalMilliseconds;
        if (fraction >= 1)
        {
            Complete();
            return;
        }
        HoldProgress = fraction;
    }

    private void Complete()
    {
        _timer.Stop();
        _clock.Reset();
        HoldProgress = 0;
        if (Command is { } command && command.CanExecute(CommandParameter))
            command.Execute(CommandParameter);
        RaiseEvent(new RoutedEventArgs(ClickEvent, this));
    }

    private void Cancel()
    {
        if (!_timer.IsEnabled)
        {
            HoldProgress = 0;
            return;
        }
        _timer.Stop();
        _clock.Reset();
        HoldProgress = 0;
    }
}
