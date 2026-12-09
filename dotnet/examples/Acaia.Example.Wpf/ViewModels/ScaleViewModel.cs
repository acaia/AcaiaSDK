using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Acaia.Sdk;

namespace Acaia.Example.Wpf.ViewModels;

/// <summary>One line of the raw data log.</summary>
/// <param name="Time">When the packet was written or received, as hours, minutes, seconds, and milliseconds.</param>
/// <param name="Direction">TX for a packet the app wrote, RX for one the scale sent.</param>
/// <param name="Hex">The bytes of the packet in hexadecimal.</param>
public sealed record LoggedPacket(string Time, string Direction, string Hex);

/// <summary>
/// The state of the scale screen: the latest readings of one connected scale, and its commands.
/// </summary>
/// <remarks>
/// The screen starts following the update sequences when it opens and stops when it closes. The
/// scale stays connected. The loops run on the UI thread, so each update is applied on the dispatcher.
/// </remarks>
public sealed class ScaleViewModel : ObservableObject
{
    /// <summary>The most lines the raw data log keeps. Onyx sends about eleven packets per second.</summary>
    public const int MaxLogLines = 300;

    private readonly CancellationTokenSource observing = new();
    private Weight? weight;
    private ScaleTimer? timer;
    private int? battery;
    private ScaleStatus? status;
    private string? errorMessage;
    private bool isLogPaused;
    private double weightInterval;
    private double timerInterval;

    /// <summary>Creates the screen of a connected scale and starts following its updates.</summary>
    /// <param name="scale">The connected scale.</param>
    /// <param name="close">Goes back to the scan screen.</param>
    public ScaleViewModel(AcaiaScale scale, Action<AcaiaScale> close)
    {
        Scale = scale;
        weightInterval = ScanViewModel.Intervals.Weight.TotalSeconds;
        timerInterval = ScanViewModel.Intervals.Timer.TotalSeconds;
        BackCommand = new RelayCommand(() => close(scale));
        TareCommand = Command(() => scale.TareAsync());
        StartTimerCommand = Command(() => scale.StartTimerAsync(), () => TimerAccepts(TimerState.Ready));
        StopTimerCommand = Command(() => scale.StopTimerAsync(), () => TimerAccepts(TimerState.Running));
        ResetTimerCommand = Command(() => scale.ResetTimerAsync(), () => TimerAccepts(TimerState.Stopped));
        RequestStatusCommand = Command(() => scale.RequestStatusAsync());
        ToggleLogCommand = new RelayCommand(() => IsLogPaused = !IsLogPaused);
        ClearLogCommand = new RelayCommand(Log.Clear);
        StartObserving();
    }

    /// <summary>The weight and timer intervals the screen offers, in seconds.</summary>
    public static IReadOnlyList<double> IntervalChoices { get; } = [0.1, 0.2, 0.5, 1.0];

    /// <summary>The connected scale.</summary>
    public AcaiaScale Scale { get; }

    /// <summary>The Bluetooth name of the scale.</summary>
    public string Name => Scale.Name;

    /// <summary>The weight with the number of decimal places the scale reports, or a placeholder.</summary>
    public string WeightText => weight is { } current
        ? current.Value.ToString("F" + current.DecimalPlaces.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture)
        : "—";

    /// <summary>The unit of the weight, and whether it has settled.</summary>
    public string UnitText => (weight?.Unit == WeightUnit.Ounces ? "oz" : "g") + (weight?.IsStable == false ? " (changing)" : "");

    /// <summary>
    /// The elapsed time as minutes, seconds, and tenths, with the timer state when the scale reports
    /// it, or a note that the scale has no timer.
    /// </summary>
    public string TimerText
    {
        get
        {
            if (!Scale.HasTimer)
            {
                return "No timer";
            }
            var tenths = (long)Math.Round((timer?.Elapsed ?? TimeSpan.Zero).TotalMilliseconds / 100);
            var text = string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}.{2}", tenths / 600, tenths / 10 % 60, tenths % 10);
            return timer?.State is { } state ? $"{text} ({state})" : text;
        }
    }

    /// <summary>The latest battery level, or a placeholder.</summary>
    public string BatteryText => battery is { } level ? $"Battery {level} %" : "Battery —";

    /// <summary>The latest status: the battery level and, when the scale reports it, the unit.</summary>
    public string StatusText => status is { } current
        ? $"Status: battery {current.BatteryPercent} %" + (current.Unit is { } unit ? (unit == WeightUnit.Ounces ? ", oz" : ", g") : "")
        : "Status: —";

    /// <summary>The last command error, as text for the user.</summary>
    public string? ErrorMessage
    {
        get => errorMessage;
        private set
        {
            if (Set(ref errorMessage, value))
            {
                Raise(nameof(HasError));
            }
        }
    }

    /// <summary>Whether there is an error to show.</summary>
    public bool HasError => ErrorMessage is not null;

    /// <summary>The raw data log: the newest packets written to the scale and received from it.</summary>
    public ObservableCollection<LoggedPacket> Log { get; } = [];

    /// <summary>Whether the log ignores new packets, so that it can be read.</summary>
    public bool IsLogPaused
    {
        get => isLogPaused;
        private set
        {
            if (Set(ref isLogPaused, value))
            {
                Raise(nameof(ToggleLogText));
            }
        }
    }

    /// <summary>The label of the button that pauses and resumes the log.</summary>
    public string ToggleLogText => IsLogPaused ? "Resume" : "Pause";

    /// <summary>The time between two weight reports, in seconds. Setting it asks the scale for it.</summary>
    public double WeightInterval
    {
        get => weightInterval;
        set
        {
            if (Set(ref weightInterval, value))
            {
                _ = SetIntervalsAsync();
            }
        }
    }

    /// <summary>The time between two timer reports, in seconds. Setting it asks the scale for it.</summary>
    public double TimerInterval
    {
        get => timerInterval;
        set
        {
            if (Set(ref timerInterval, value))
            {
                _ = SetIntervalsAsync();
            }
        }
    }

    /// <summary>Goes back to the list.</summary>
    public ICommand BackCommand { get; }

    /// <summary>Sets the current weight as zero.</summary>
    public ICommand TareCommand { get; }

    /// <summary>
    /// Whether a timer command that acts in <paramref name="state"/> has an effect now. Scales without
    /// a timer state accept every command, and scales without a timer none.
    /// </summary>
    private bool TimerAccepts(TimerState state) => Scale.HasTimer && (timer?.State is null || timer.State == state);

    /// <summary>Starts the timer.</summary>
    public ICommand StartTimerCommand { get; }

    /// <summary>Stops the timer.</summary>
    public ICommand StopTimerCommand { get; }

    /// <summary>Returns the timer to zero.</summary>
    public ICommand ResetTimerCommand { get; }

    /// <summary>Asks the scale for its status.</summary>
    public ICommand RequestStatusCommand { get; }

    /// <summary>Pauses or resumes the log.</summary>
    public ICommand ToggleLogCommand { get; }

    /// <summary>Empties the log.</summary>
    public ICommand ClearLogCommand { get; }

    /// <summary>Stops following the updates. The scale stays connected.</summary>
    public void StopObserving() => observing.Cancel();

    /// <summary>Starts one loop per update sequence. Each runs until the screen closes or the scale disconnects.</summary>
    private void StartObserving()
    {
        var token = observing.Token;
        _ = Observe(Scale.WeightUpdates(token), value => { weight = value; Raise(nameof(WeightText)); Raise(nameof(UnitText)); });
        _ = Observe(Scale.TimerUpdates(token), value => { timer = value; Raise(nameof(TimerText)); CommandManager.InvalidateRequerySuggested(); });
        _ = Observe(Scale.BatteryUpdates(token), value => { battery = value; Raise(nameof(BatteryText)); });
        _ = Observe(Scale.StatusUpdates(token), value => { status = value; Raise(nameof(StatusText)); });
        // The raw packets start with the recent ones, so the log also shows the connection sequence.
        _ = Observe(Scale.RawPackets(token), Append);
    }

    /// <summary>Applies every value of one sequence. Closing the screen ends the loop.</summary>
    private async Task Observe<T>(IAsyncEnumerable<T> updates, Action<T> apply)
    {
        try
        {
            await foreach (var value in updates)
            {
                apply(value);
            }
        }
        catch (OperationCanceledException) when (observing.IsCancellationRequested)
        {
            // The screen closed.
        }
        catch (Exception error)
        {
            ErrorMessage = error.Message;
        }
    }

    /// <summary>Adds one packet to the log, keeping the newest lines.</summary>
    private void Append(RawPacket packet)
    {
        if (IsLogPaused)
        {
            return;
        }
        var time = packet.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        Log.Add(new LoggedPacket(time, packet.Direction == PacketDirection.Sent ? "TX" : "RX", packet.HexString));
        while (Log.Count > MaxLogLines)
        {
            Log.RemoveAt(0);
        }
    }

    /// <summary>
    /// Asks the scale to report at the selected intervals. The scale does not confirm it: the rates
    /// of the weight and timer readings show the result.
    /// </summary>
    private async Task SetIntervalsAsync()
    {
        var intervals = ScanViewModel.Intervals with
        {
            Weight = TimeSpan.FromSeconds(WeightInterval),
            Timer = TimeSpan.FromSeconds(TimerInterval),
        };
        try
        {
            await Scale.SetEventIntervalsAsync(intervals);
            ErrorMessage = null;
        }
        catch (Exception error)
        {
            // Nothing awaits this task, so the failure is shown here.
            ErrorMessage = error.Message;
        }
    }

    /// <summary>A command that sends one command to the scale.</summary>
    private RelayCommand Command(Func<Task> send, Func<bool>? canExecute = null) =>
        new(() => Perform(send), error => ErrorMessage = error.Message, canExecute);

    /// <summary>Sends one command and keeps the error, if any, for the screen to show.</summary>
    private async Task Perform(Func<Task> send)
    {
        try
        {
            await send();
            ErrorMessage = null;
        }
        catch (AcaiaException error)
        {
            ErrorMessage = error.Message;
        }
    }
}
