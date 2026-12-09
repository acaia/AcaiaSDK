using System.Runtime.ExceptionServices;
using System.Windows.Input;

namespace Acaia.Example.Wpf.ViewModels;

/// <summary>
/// A command that runs an asynchronous action. While the action runs, the command is disabled. A
/// failure of the action goes to the error handler, so that the view can show it.
/// </summary>
public sealed class RelayCommand : ICommand
{
    private readonly Func<Task> execute;
    private readonly Func<bool>? canExecute;
    private readonly Action<Exception> onError;
    private bool isRunning;

    /// <summary>Creates a command.</summary>
    /// <param name="execute">The action.</param>
    /// <param name="onError">Receives a failure of the action.</param>
    /// <param name="canExecute">Whether the command is enabled, or <see langword="null"/> when it always is.</param>
    public RelayCommand(Func<Task> execute, Action<Exception> onError, Func<bool>? canExecute = null)
    {
        this.execute = execute;
        this.onError = onError;
        this.canExecute = canExecute;
    }

    /// <summary>Creates a command with a synchronous action.</summary>
    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(() => { execute(); return Task.CompletedTask; }, error => ExceptionDispatchInfo.Throw(error), canExecute)
    {
    }

    /// <inheritdoc/>
    /// <remarks>WPF asks again after each input event, and after <see cref="CommandManager.InvalidateRequerySuggested"/>.</remarks>
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    /// <inheritdoc/>
    public bool CanExecute(object? parameter) => !isRunning && (canExecute?.Invoke() ?? true);

    /// <inheritdoc/>
    public async void Execute(object? parameter)
    {
        isRunning = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await execute();
        }
        catch (Exception error)
        {
            onError(error);
        }
        finally
        {
            isRunning = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
