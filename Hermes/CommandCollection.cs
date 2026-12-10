using System.Collections.ObjectModel;
using System.Windows.Input;
using Hermes.Interfaces;

namespace Hermes;

/// <summary>
/// Thread-safe registry of child commands shared by all composite commands.
/// Re-raises the owner's CanExecuteChanged when any child changes (or becomes active/inactive).
/// </summary>
internal sealed class CommandCollection
{
    private readonly List<ICommand> _commands = new();
    private readonly object _lock = new();
    private readonly Action _changed;
    private IReadOnlyList<ICommand> _snapshot = Array.Empty<ICommand>();
    private ReadOnlyCollection<ICommand> _registered = Array.AsReadOnly(Array.Empty<ICommand>());

    public CommandCollection(Action changed) => _changed = changed;

    /// <summary>When true, commands implementing IActiveAware with IsActive == false are ignored.</summary>
    public bool RespectIsActive { get; set; }

    public bool Add(ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (_lock)
        {
            if (_commands.Contains(command)) return false;
            _commands.Add(command);
            command.CanExecuteChanged += OnChanged;
            if (command is IActiveAware active)
                active.IsActiveChanged += OnChanged;
            UpdateSnapshot();
        }
        _changed();
        return true;
    }

    public bool Remove(ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        bool removed;
        lock (_lock)
        {
            removed = _commands.Remove(command);
            if (removed)
            {
                Detach(command);
                UpdateSnapshot();
            }
        }
        if (removed) _changed();
        return removed;
    }

    public void Clear()
    {
        lock (_lock)
        {
            foreach (var command in _commands)
                Detach(command);
            _commands.Clear();
            UpdateSnapshot();
        }
    }

    public ReadOnlyCollection<ICommand> All() => Volatile.Read(ref _registered);

    /// <summary>Stable snapshot of participating commands for one execution.</summary>
    public IReadOnlyList<ICommand> Snapshot()
    {
        var commands = Volatile.Read(ref _snapshot);
        return RespectIsActive ? commands.Where(IsParticipating).ToArray() : commands;
    }

    public bool CanExecute(object? parameter, bool requireAll)
    {
        var commands = Volatile.Read(ref _snapshot);
        bool filter = RespectIsActive;
        bool hasParticipants = false;
        for (int i = 0; i < commands.Count; i++)
        {
            var command = commands[i];
            if (filter && !IsParticipating(command))
                continue;

            hasParticipants = true;
            if (command.CanExecute(parameter) != requireAll)
                return !requireAll;
        }
        return requireAll && hasParticipants;
    }

    private static bool IsParticipating(ICommand command) => command is not IActiveAware { IsActive: false };

    private void UpdateSnapshot()
    {
        var snapshot = _commands.ToArray();
        Volatile.Write(ref _snapshot, snapshot);
        Volatile.Write(ref _registered, Array.AsReadOnly(snapshot));
    }

    private void Detach(ICommand command)
    {
        command.CanExecuteChanged -= OnChanged;
        if (command is IActiveAware active)
            active.IsActiveChanged -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => _changed();
}
