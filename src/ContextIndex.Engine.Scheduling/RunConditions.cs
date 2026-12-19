// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
namespace ContextIndex.Engine.Scheduling;

/// <summary>
/// Something that can hold runs back: battery, a metered network, a busy user. The engine does not ask the operating system; the host
/// knows and tells.
/// </summary>
public interface IRunCondition
{
    /// <summary>Short stable name for status and events, for example <c>OnBattery</c>.</summary>
    string Name { get; }

    /// <summary>Whether runs may work now. Must answer at once; an exception counts as no.</summary>
    bool AllowsRuns { get; }

    /// <summary>Raised after <see cref="AllowsRuns"/> changed.</summary>
    event EventHandler? Changed;
}

/// <summary>A condition the host switches, for example from its battery or network notification.</summary>
public sealed class RunSwitch : IRunCondition
{
    private volatile bool _allowsRuns;

    /// <summary>Creates a switch.</summary>
    public RunSwitch(string name, bool allowsRuns = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
        _allowsRuns = allowsRuns;
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public string Name { get; }

    /// <inheritdoc/>
    public bool AllowsRuns => _allowsRuns;

    /// <summary>Allows runs or holds them back.</summary>
    public void Set(bool allowsRuns)
    {
        _allowsRuns = allowsRuns;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Holds runs back while the user is active, until no activity was reported for a while.</summary>
public sealed class UserActivityCondition : IRunCondition, IDisposable
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly TimeSpan _idleTime;
    private readonly ITimer _timer;
    private long _lastActivity;
    private bool _active;
    private bool _disposed;

    /// <summary>Creates the condition; runs are allowed until the first activity.</summary>
    /// <param name="idleTime">How long the user must be inactive.</param>
    /// <param name="timeProvider">The clock; replaced in tests.</param>
    public UserActivityCondition(TimeSpan idleTime, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(idleTime, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(idleTime, TimeSpan.FromDays(1));
        _idleTime = idleTime;
        _time = timeProvider ?? TimeProvider.System;
        _timer = _time.CreateTimer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public string Name => "UserActive";

    /// <inheritdoc/>
    public bool AllowsRuns
    {
        get
        {
            lock (_gate)
            {
                return !_active;
            }
        }
    }

    /// <summary>The user did something. Cheap: call it for every input.</summary>
    public void ReportActivity()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _lastActivity = _time.GetTimestamp();
            if (_active)
            {
                return;
            }
            _active = true;
            _timer.Change(_idleTime, Timeout.InfiniteTimeSpan);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops the timer; runs are allowed from then on.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _active = false;
        }
        _timer.Dispose();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnTimer()
    {
        lock (_gate)
        {
            if (!_active || _disposed)
            {
                return;
            }
            var remaining = _idleTime - _time.GetElapsedTime(_lastActivity);
            if (remaining > TimeSpan.Zero)
            {
                _timer.Change(TimerDelay.RoundUp(remaining), Timeout.InfiniteTimeSpan);
                return;
            }
            _active = false;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal static class TimerDelay
{
    private static readonly TimeSpan Longest = TimeSpan.FromDays(1);

    /// <summary>
    /// Whole milliseconds, at least one: timers cut off fractions, and one that fires too early would be set again and again. At most a
    /// day, because timers have a longest time.
    /// </summary>
    public static TimeSpan RoundUp(TimeSpan delay) =>
        delay >= Longest ? Longest : TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(delay.TotalMilliseconds)));
}
