using System;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ExaWallpaper.Services;

public class PowerMonitorService : IDisposable
{
    public event Action<bool>? PowerPauseStateChanged;
    public event Action<bool>? SessionLockStateChanged;
    public event Action? ResumedFromSleep;

    public bool IsSuspended { get; private set; } = false;
    public bool IsOnBattery { get; private set; } = false;
    public bool IsSessionLocked { get; private set; } = false;

    public PowerMonitorService()
    {
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        CheckBatteryStatus(notify: false);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        switch (e.Mode)
        {
            case PowerModes.Suspend:
                IsSuspended = true;
                PowerPauseStateChanged?.Invoke(true);
                break;

            case PowerModes.Resume:
                IsSuspended = false;
                CheckBatteryStatus(notify: false);
                PowerPauseStateChanged?.Invoke(IsOnBattery);
                ResumedFromSleep?.Invoke();
                break;

            case PowerModes.StatusChange:
                CheckBatteryStatus(notify: true);
                break;
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.ConsoleDisconnect)
        {
            IsSessionLocked = true;
            SessionLockStateChanged?.Invoke(true);
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect)
        {
            IsSessionLocked = false;
            CheckBatteryStatus(notify: false);
            SessionLockStateChanged?.Invoke(false);
        }
    }

    public void CheckBatteryStatus(bool notify = true)
    {
        var powerLine = SystemInformation.PowerStatus.PowerLineStatus;
        bool onBattery = powerLine == PowerLineStatus.Offline;

        if (onBattery != IsOnBattery)
        {
            IsOnBattery = onBattery;
            if (notify)
            {
                PowerPauseStateChanged?.Invoke(IsSuspended || IsOnBattery);
            }
        }
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
    }
}
