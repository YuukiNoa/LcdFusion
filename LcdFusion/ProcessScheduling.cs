using System;
using System.Runtime.InteropServices;

namespace LcdFusion
{
    // Opts LcdFusion out of Windows 11 EcoQoS / Timer Resolution Throttling and requests 1 ms timer
    // granularity while actively streaming animated content to an external USB LCD.
    internal static class ProcessScheduling
    {
        private const int ProcessPowerThrottling = 4;
        private const uint ProcessPowerThrottlingCurrentVersion = 1;
        private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;
        private const uint ProcessPowerThrottlingIgnoreTimerResolution = 0x4;

        private static readonly object Sync = new object();
        private static volatile bool _highPerfActive;
        private static bool _timerPeriodActive;

        public static void SetHighPerformanceMode(bool enabled)
        {
            if (_highPerfActive == enabled) return;
            lock (Sync)
            {
                if (_highPerfActive == enabled) return;
                _highPerfActive = enabled;

                if (enabled)
                {
                    ApplyPowerThrottlingOptOut(true);
                    if (!_timerPeriodActive)
                    {
                        try
                        {
                            if (timeBeginPeriod(1) == 0)
                                _timerPeriodActive = true;
                        }
                        catch { }
                    }
                }
                else
                {
                    if (_timerPeriodActive)
                    {
                        try { timeEndPeriod(1); } catch { }
                        _timerPeriodActive = false;
                    }
                    ApplyPowerThrottlingOptOut(false);
                }
            }
        }

        private static void ApplyPowerThrottlingOptOut(bool disableThrottling)
        {
            try
            {
                IntPtr self = GetCurrentProcess();
                int size = Marshal.SizeOf(typeof(PROCESS_POWER_THROTTLING_STATE));

                if (disableThrottling)
                {
                    // SetProcessInformation replaces the entire mask; set both flags in one call first.
                    var combined = new PROCESS_POWER_THROTTLING_STATE
                    {
                        Version = ProcessPowerThrottlingCurrentVersion,
                        ControlMask = ProcessPowerThrottlingExecutionSpeed | ProcessPowerThrottlingIgnoreTimerResolution,
                        StateMask = 0u
                    };
                    if (!SetProcessInformation(self, ProcessPowerThrottling, ref combined, (uint)size))
                    {
                        // Windows 10 rejects IGNORE_TIMER_RESOLUTION (0x4); fall back to EXECUTION_SPEED only.
                        var execOnly = new PROCESS_POWER_THROTTLING_STATE
                        {
                            Version = ProcessPowerThrottlingCurrentVersion,
                            ControlMask = ProcessPowerThrottlingExecutionSpeed,
                            StateMask = 0u
                        };
                        SetProcessInformation(self, ProcessPowerThrottling, ref execOnly, (uint)size);
                    }
                }
                else
                {
                    var restore = new PROCESS_POWER_THROTTLING_STATE
                    {
                        Version = ProcessPowerThrottlingCurrentVersion,
                        ControlMask = 0u,
                        StateMask = 0u
                    };
                    SetProcessInformation(self, ProcessPowerThrottling, ref restore, (uint)size);
                }
            }
            catch
            {
                // Older Windows versions without SetProcessInformation(ProcessPowerThrottling).
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(
            IntPtr hProcess,
            int processInformationClass,
            ref PROCESS_POWER_THROTTLING_STATE processInformation,
            uint processInformationSize);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);
    }
}
