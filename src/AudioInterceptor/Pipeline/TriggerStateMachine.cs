using AudioInterceptor.Config;

namespace AudioInterceptor.Pipeline;

/// <summary>
/// State of a single trigger.
/// </summary>
public enum TriggerState
{
    /// <summary>
    /// Waiting for detection.
    /// </summary>
    Idle,

    /// <summary>
    /// Trigger detected, preparing to replace.
    /// </summary>
    Detected,

    /// <summary>
    /// Replacement audio is playing.
    /// </summary>
    Replacing,

    /// <summary>
    /// Cooldown period after replacement.
    /// </summary>
    Cooldown
}

/// <summary>
/// Event args for trigger state changes.
/// </summary>
public class TriggerStateChangedEventArgs : EventArgs
{
    public string TriggerId { get; init; } = string.Empty;
    public TriggerState OldState { get; init; }
    public TriggerState NewState { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// Manages the state machine for a single trigger.
/// </summary>
public class TriggerStateMachine
{
    private readonly TriggerConfig _config;
    private readonly object _lock = new();

    private TriggerState _state = TriggerState.Idle;
    private DateTime _stateEnteredAt = DateTime.UtcNow;
    private DateTime? _cooldownEndsAt;
    private float _lastConfidence;
    private int _lastMatchingHashes;

    public event EventHandler<TriggerStateChangedEventArgs>? StateChanged;

    public TriggerStateMachine(TriggerConfig config)
    {
        _config = config;
    }

    /// <summary>
    /// Trigger configuration.
    /// </summary>
    public TriggerConfig Config => _config;

    /// <summary>
    /// Trigger ID.
    /// </summary>
    public string Id => _config.Id;

    /// <summary>
    /// Current state.
    /// </summary>
    public TriggerState State
    {
        get { lock (_lock) return _state; }
    }

    /// <summary>
    /// Time spent in current state.
    /// </summary>
    public TimeSpan TimeInState
    {
        get { lock (_lock) return DateTime.UtcNow - _stateEnteredAt; }
    }

    /// <summary>
    /// Remaining cooldown time (zero if not in cooldown).
    /// </summary>
    public TimeSpan RemainingCooldown
    {
        get
        {
            lock (_lock)
            {
                if (_state != TriggerState.Cooldown || _cooldownEndsAt == null)
                    return TimeSpan.Zero;

                var remaining = _cooldownEndsAt.Value - DateTime.UtcNow;
                return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }
        }
    }

    /// <summary>
    /// Last detection confidence.
    /// </summary>
    public float LastConfidence
    {
        get { lock (_lock) return _lastConfidence; }
    }

    /// <summary>
    /// Check if this trigger can be activated (not in cooldown or replacing).
    /// </summary>
    public bool CanActivate
    {
        get
        {
            lock (_lock)
            {
                // Check if cooldown has expired
                if (_state == TriggerState.Cooldown && _cooldownEndsAt != null)
                {
                    if (DateTime.UtcNow >= _cooldownEndsAt.Value)
                    {
                        TransitionTo(TriggerState.Idle);
                    }
                }

                return _state == TriggerState.Idle;
            }
        }
    }

    /// <summary>
    /// Report a detection for this trigger.
    /// </summary>
    /// <param name="confidence">Detection confidence.</param>
    /// <param name="matchingHashes">Number of matching hashes.</param>
    /// <returns>True if trigger should activate.</returns>
    public bool ReportDetection(float confidence, int matchingHashes)
    {
        lock (_lock)
        {
            _lastConfidence = confidence;
            _lastMatchingHashes = matchingHashes;

            // Check threshold
            if (confidence < _config.Threshold)
                return false;

            // Check if we can activate
            if (!CanActivate)
                return false;

            // Transition to Detected
            TransitionTo(TriggerState.Detected);
            return true;
        }
    }

    /// <summary>
    /// Mark this trigger as now playing replacement audio.
    /// </summary>
    public void StartReplacing()
    {
        lock (_lock)
        {
            if (_state == TriggerState.Detected || _state == TriggerState.Idle)
            {
                TransitionTo(TriggerState.Replacing);
            }
        }
    }

    /// <summary>
    /// Mark replacement as complete, enter cooldown.
    /// </summary>
    public void StopReplacing()
    {
        lock (_lock)
        {
            if (_state == TriggerState.Replacing)
            {
                _cooldownEndsAt = DateTime.UtcNow.AddSeconds(_config.CooldownSeconds);
                TransitionTo(TriggerState.Cooldown);
            }
        }
    }

    /// <summary>
    /// Force transition to idle (e.g., on user command).
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            _cooldownEndsAt = null;
            TransitionTo(TriggerState.Idle);
        }
    }

    /// <summary>
    /// Cancel cooldown early.
    /// </summary>
    public void CancelCooldown()
    {
        lock (_lock)
        {
            if (_state == TriggerState.Cooldown)
            {
                _cooldownEndsAt = null;
                TransitionTo(TriggerState.Idle);
            }
        }
    }

    private void TransitionTo(TriggerState newState)
    {
        if (_state == newState) return;

        var oldState = _state;
        _state = newState;
        _stateEnteredAt = DateTime.UtcNow;

        StateChanged?.Invoke(this, new TriggerStateChangedEventArgs
        {
            TriggerId = _config.Id,
            OldState = oldState,
            NewState = newState,
            Timestamp = _stateEnteredAt
        });
    }
}

/// <summary>
/// Manages all trigger state machines.
/// </summary>
public class TriggerManager
{
    private readonly Dictionary<string, TriggerStateMachine> _triggers = new();
    private readonly object _lock = new();

    private string? _activeTriggerId;
    private readonly InterruptPolicy _interruptPolicy;
    private readonly Queue<string> _pendingQueue = new();

    public event EventHandler<TriggerStateChangedEventArgs>? TriggerStateChanged;
    public event EventHandler<string>? LogMessage;

    public TriggerManager(InterruptPolicy interruptPolicy = InterruptPolicy.Ignore)
    {
        _interruptPolicy = interruptPolicy;
    }

    /// <summary>
    /// Currently active (replacing) trigger ID.
    /// </summary>
    public string? ActiveTriggerId
    {
        get { lock (_lock) return _activeTriggerId; }
    }

    /// <summary>
    /// Number of triggers registered.
    /// </summary>
    public int Count
    {
        get { lock (_lock) return _triggers.Count; }
    }

    /// <summary>
    /// Register a trigger.
    /// </summary>
    public void RegisterTrigger(TriggerConfig config)
    {
        lock (_lock)
        {
            var machine = new TriggerStateMachine(config);
            machine.StateChanged += OnTriggerStateChanged;
            _triggers[config.Id] = machine;
        }
    }

    /// <summary>
    /// Get a trigger state machine by ID.
    /// </summary>
    public TriggerStateMachine? GetTrigger(string id)
    {
        lock (_lock)
        {
            return _triggers.TryGetValue(id, out var trigger) ? trigger : null;
        }
    }

    /// <summary>
    /// Get all triggers.
    /// </summary>
    public IEnumerable<TriggerStateMachine> GetAllTriggers()
    {
        lock (_lock)
        {
            return _triggers.Values.ToList();
        }
    }

    /// <summary>
    /// Report a detection and determine if replacement should start.
    /// </summary>
    /// <param name="triggerId">ID of the detected trigger.</param>
    /// <param name="confidence">Detection confidence.</param>
    /// <param name="matchingHashes">Number of matching hashes.</param>
    /// <returns>Trigger ID to activate, or null if no action needed.</returns>
    public string? ReportDetection(string triggerId, float confidence, int matchingHashes)
    {
        lock (_lock)
        {
            if (!_triggers.TryGetValue(triggerId, out var trigger))
                return null;

            // Check if we're already replacing something
            if (_activeTriggerId != null)
            {
                switch (_interruptPolicy)
                {
                    case InterruptPolicy.Ignore:
                        // Ignore new triggers while replacing
                        Log($"Ignoring trigger '{triggerId}' - currently replacing '{_activeTriggerId}'");
                        return null;

                    case InterruptPolicy.Switch:
                        // Allow switch to new trigger
                        if (triggerId != _activeTriggerId && trigger.ReportDetection(confidence, matchingHashes))
                        {
                            Log($"Switching from '{_activeTriggerId}' to '{triggerId}'");
                            // Stop current, will be handled by caller
                            return triggerId;
                        }
                        return null;

                    case InterruptPolicy.Queue:
                        // Queue for later
                        if (!_pendingQueue.Contains(triggerId) && triggerId != _activeTriggerId)
                        {
                            if (trigger.ReportDetection(confidence, matchingHashes))
                            {
                                _pendingQueue.Enqueue(triggerId);
                                Log($"Queued trigger '{triggerId}' (queue size: {_pendingQueue.Count})");
                            }
                        }
                        return null;
                }
            }

            // No active replacement, try to activate
            if (trigger.ReportDetection(confidence, matchingHashes))
            {
                return triggerId;
            }

            return null;
        }
    }

    /// <summary>
    /// Mark a trigger as now actively replacing.
    /// </summary>
    public void StartReplacing(string triggerId)
    {
        lock (_lock)
        {
            // Stop any current replacement
            if (_activeTriggerId != null && _activeTriggerId != triggerId)
            {
                if (_triggers.TryGetValue(_activeTriggerId, out var current))
                {
                    current.StopReplacing();
                }
            }

            _activeTriggerId = triggerId;

            if (_triggers.TryGetValue(triggerId, out var trigger))
            {
                trigger.StartReplacing();
            }
        }
    }

    /// <summary>
    /// Mark current replacement as complete.
    /// </summary>
    /// <returns>Next queued trigger ID, or null.</returns>
    public string? StopReplacing()
    {
        lock (_lock)
        {
            if (_activeTriggerId != null)
            {
                if (_triggers.TryGetValue(_activeTriggerId, out var trigger))
                {
                    trigger.StopReplacing();
                }
                _activeTriggerId = null;
            }

            // Check queue for next trigger
            while (_pendingQueue.Count > 0)
            {
                var nextId = _pendingQueue.Dequeue();
                if (_triggers.TryGetValue(nextId, out var next) && next.CanActivate)
                {
                    Log($"Dequeuing trigger '{nextId}'");
                    return nextId;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Reset all triggers to idle.
    /// </summary>
    public void ResetAll()
    {
        lock (_lock)
        {
            _activeTriggerId = null;
            _pendingQueue.Clear();

            foreach (var trigger in _triggers.Values)
            {
                trigger.Reset();
            }
        }
    }

    /// <summary>
    /// Cancel cooldown for a specific trigger or all triggers.
    /// </summary>
    public void CancelCooldown(string? triggerId = null)
    {
        lock (_lock)
        {
            if (triggerId != null)
            {
                if (_triggers.TryGetValue(triggerId, out var trigger))
                {
                    trigger.CancelCooldown();
                }
            }
            else
            {
                foreach (var trigger in _triggers.Values)
                {
                    trigger.CancelCooldown();
                }
            }
        }
    }

    /// <summary>
    /// Get status summary of all triggers.
    /// </summary>
    public IEnumerable<(string Id, string Name, TriggerState State, TimeSpan RemainingCooldown)> GetStatus()
    {
        lock (_lock)
        {
            return _triggers.Values
                .Select(t => (t.Id, t.Config.Name, t.State, t.RemainingCooldown))
                .ToList();
        }
    }

    private void OnTriggerStateChanged(object? sender, TriggerStateChangedEventArgs e)
    {
        TriggerStateChanged?.Invoke(this, e);
    }

    private void Log(string message)
    {
        LogMessage?.Invoke(this, message);
    }
}
