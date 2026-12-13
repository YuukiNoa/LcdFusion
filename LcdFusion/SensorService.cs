using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Management;
using System.Text;
using System.Threading;
using LibreHardwareMonitor.Hardware;

namespace LcdFusion
{
    internal sealed class SensorReading
    {
        public bool Available;
        public string Source = "None";

        // CPU
        public string CpuName = "";
        public bool HasCpuTemp; public double CpuTempC;
        public bool HasCpuLoad; public double CpuLoad;
        public bool HasCpuClock; public double CpuClockMhz;
        public bool HasCpuPower; public double CpuPowerW;
        public double[] CpuCoreLoads;

        // GPU (primary / discrete)
        public string GpuName = "";
        public bool HasGpuTemp; public double GpuTempC;
        public bool HasGpuHotSpot; public double GpuHotSpotC;
        public bool HasGpuLoad; public double GpuLoad;
        public bool HasGpuClock; public double GpuClockMhz;
        public bool HasGpuMemClock; public double GpuMemClockMhz;
        public bool HasGpuPower; public double GpuPowerW;
        public bool HasGpuVram; public double GpuVramUsedMb; public double GpuVramTotalMb;
        public bool HasGpuFan; public double GpuFanRpm;
        public bool HasGpuFanPct; public double GpuFanPct;

        // RAM
        public bool HasRamLoad; public double RamLoad; public double RamUsedGb; public double RamTotalGb;
    }

    // Reads CPU/GPU/RAM sensors. Primary source is bundled LibreHardwareMonitorLib 0.9.6+ (PawnIO),
    // caching resolved primary CPU/GPU/Memory nodes so unused/sleeping dGPUs are not woken on every tick.
    // Falls back to HWiNFO shared memory or LHM/OHM WMI with failure cooldown TTLs.
    internal static class SensorService
    {
        private const long FallbackCooldownMs = 30000;
        private const long LhmReopenBackoffMs = 5000;

        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly SensorSmoother Smoother = new SensorSmoother();
        private static int _closeEpoch;

        private static long _hwInfoBackoffUntilMs;
        private static long _wmiLhmBackoffUntilMs;
        private static long _wmiOhmBackoffUntilMs;

        public static SensorReading Read()
        {
            int epoch = Volatile.Read(ref _closeEpoch);
            long now = Clock.ElapsedMilliseconds;
            SensorReading reading = null;

            try
            {
                SensorReading lhm = ReadLhm(now);
                if (lhm.Available) reading = lhm;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Sensors", "LHM read exception: " + ex.Message);
            }

            if (reading == null && now >= Volatile.Read(ref _hwInfoBackoffUntilMs))
            {
                SensorReading hw = ReadHwInfo();
                if (hw.Available) reading = hw;
                else Volatile.Write(ref _hwInfoBackoffUntilMs, now + FallbackCooldownMs);
            }

            if (reading == null && now >= Volatile.Read(ref _wmiLhmBackoffUntilMs))
            {
                SensorReading wmi = ReadWmi("root\\LibreHardwareMonitor", "LibreHardwareMonitor");
                if (wmi.Available) reading = wmi;
                else Volatile.Write(ref _wmiLhmBackoffUntilMs, now + FallbackCooldownMs);
            }

            if (reading == null && now >= Volatile.Read(ref _wmiOhmBackoffUntilMs))
            {
                SensorReading ohm = ReadWmi("root\\OpenHardwareMonitor", "OpenHardwareMonitor");
                if (ohm.Available) reading = ohm;
                else Volatile.Write(ref _wmiOhmBackoffUntilMs, now + FallbackCooldownMs);
            }

            if (reading == null) return new SensorReading();

            // Skip smoothing if Close() ran concurrently while we were sampling.
            if (Volatile.Read(ref _closeEpoch) == epoch)
                Smoother.Apply(reading, Clock.ElapsedMilliseconds);

            return reading;
        }

        public static void Close()
        {
            Interlocked.Increment(ref _closeEpoch);
            lock (LhmLock)
            {
                CloseComputerLocked();
                _lhmBackoffUntilMs = 0;
                _lhmConsecutiveErrors = 0;
            }
            Volatile.Write(ref _hwInfoBackoffUntilMs, 0);
            Volatile.Write(ref _wmiLhmBackoffUntilMs, 0);
            Volatile.Write(ref _wmiOhmBackoffUntilMs, 0);
            Smoother.Reset();
        }

        // Smooths instantaneous hardware sensor spikes (especially AMD Tctl/Tdie and Intel CPU Package)
        // using a 3-sample median filter + EMA for CPU temperature, and gentle EMA for GPU/load/power.
        internal sealed class SensorSmoother
        {
            private const long StaleResetMs = 10000;
            private const double CpuTempAlpha = 0.35;
            private const double GeneralAlpha = 0.35;

            private readonly object _sync = new object();
            private long _lastMs = -1;

            private bool _hasCpuTemp;
            private double _cpuTemp0, _cpuTemp1, _cpuTemp2;
            private double _cpuTempEma;

            private bool _hasGpuTemp; private double _gpuTempEma;
            private bool _hasCpuLoad; private double _cpuLoadEma;
            private bool _hasGpuLoad; private double _gpuLoadEma;
            private bool _hasCpuPower; private double _cpuPowerEma;
            private bool _hasGpuPower; private double _gpuPowerEma;

            public void Reset()
            {
                lock (_sync)
                {
                    ResetLocked();
                }
            }

            private void ResetLocked()
            {
                _lastMs = -1;
                _hasCpuTemp = false;
                _hasGpuTemp = false;
                _hasCpuLoad = false;
                _hasGpuLoad = false;
                _hasCpuPower = false;
                _hasGpuPower = false;
            }

            public void Apply(SensorReading r, long nowMs)
            {
                if (r == null || !r.Available) return;
                lock (_sync)
                {
                    if (_lastMs >= 0 && (nowMs - _lastMs) > StaleResetMs)
                        ResetLocked();
                    _lastMs = nowMs;

                    if (r.HasCpuTemp && IsValidTemp(r.CpuTempC))
                    {
                        if (!_hasCpuTemp)
                        {
                            _cpuTemp0 = _cpuTemp1 = _cpuTemp2 = _cpuTempEma = r.CpuTempC;
                            _hasCpuTemp = true;
                        }
                        else
                        {
                            _cpuTemp0 = _cpuTemp1;
                            _cpuTemp1 = _cpuTemp2;
                            _cpuTemp2 = r.CpuTempC;
                            double med = Median3(_cpuTemp0, _cpuTemp1, _cpuTemp2);
                            _cpuTempEma += CpuTempAlpha * (med - _cpuTempEma);
                        }
                        r.CpuTempC = _cpuTempEma;
                    }
                    else if (r.HasCpuTemp)
                    {
                        if (_hasCpuTemp) r.CpuTempC = _cpuTempEma;
                        else { r.HasCpuTemp = false; r.CpuTempC = 0; }
                    }

                    if (r.HasGpuTemp && IsValidTemp(r.GpuTempC))
                    {
                        _gpuTempEma = _hasGpuTemp ? _gpuTempEma + GeneralAlpha * (r.GpuTempC - _gpuTempEma) : r.GpuTempC;
                        _hasGpuTemp = true;
                        r.GpuTempC = _gpuTempEma;
                    }
                    else if (r.HasGpuTemp)
                    {
                        if (_hasGpuTemp) r.GpuTempC = _gpuTempEma;
                        else { r.HasGpuTemp = false; r.GpuTempC = 0; }
                    }

                    if (r.HasCpuLoad && IsFinite(r.CpuLoad))
                    {
                        double clamped = Clamp(r.CpuLoad, 0, 100);
                        _cpuLoadEma = _hasCpuLoad ? _cpuLoadEma + GeneralAlpha * (clamped - _cpuLoadEma) : clamped;
                        _hasCpuLoad = true;
                        r.CpuLoad = _cpuLoadEma;
                    }
                    else if (r.HasCpuLoad)
                    {
                        if (_hasCpuLoad) r.CpuLoad = _cpuLoadEma;
                        else { r.HasCpuLoad = false; r.CpuLoad = 0; }
                    }

                    if (r.HasGpuLoad && IsFinite(r.GpuLoad))
                    {
                        double clamped = Clamp(r.GpuLoad, 0, 100);
                        _gpuLoadEma = _hasGpuLoad ? _gpuLoadEma + GeneralAlpha * (clamped - _gpuLoadEma) : clamped;
                        _hasGpuLoad = true;
                        r.GpuLoad = _gpuLoadEma;
                    }
                    else if (r.HasGpuLoad)
                    {
                        if (_hasGpuLoad) r.GpuLoad = _gpuLoadEma;
                        else { r.HasGpuLoad = false; r.GpuLoad = 0; }
                    }

                    if (r.HasCpuPower && IsFinite(r.CpuPowerW) && r.CpuPowerW >= 0 && r.CpuPowerW <= 1000)
                    {
                        _cpuPowerEma = _hasCpuPower ? _cpuPowerEma + GeneralAlpha * (r.CpuPowerW - _cpuPowerEma) : r.CpuPowerW;
                        _hasCpuPower = true;
                        r.CpuPowerW = _cpuPowerEma;
                    }
                    else if (r.HasCpuPower)
                    {
                        if (_hasCpuPower) r.CpuPowerW = _cpuPowerEma;
                        else { r.HasCpuPower = false; r.CpuPowerW = 0; }
                    }

                    if (r.HasGpuPower && IsFinite(r.GpuPowerW) && r.GpuPowerW >= 0 && r.GpuPowerW <= 1500)
                    {
                        _gpuPowerEma = _hasGpuPower ? _gpuPowerEma + GeneralAlpha * (r.GpuPowerW - _gpuPowerEma) : r.GpuPowerW;
                        _hasGpuPower = true;
                        r.GpuPowerW = _gpuPowerEma;
                    }
                    else if (r.HasGpuPower)
                    {
                        if (_hasGpuPower) r.GpuPowerW = _gpuPowerEma;
                        else { r.HasGpuPower = false; r.GpuPowerW = 0; }
                    }
                }
            }

            private static double Median3(double a, double b, double c)
            {
                if (a > b) { double t = a; a = b; b = t; }
                if (b > c) { double t = b; b = c; c = t; }
                if (a > b) { double t = a; a = b; b = t; }
                return b;
            }

            private static double Clamp(double v, double lo, double hi)
            {
                if (double.IsNaN(v)) return lo;
                return v < lo ? lo : (v > hi ? hi : v);
            }
        }

        private static bool IsFinite(double v)
        {
            return !double.IsNaN(v) && !double.IsInfinity(v);
        }

        private static bool IsValidTemp(double v)
        {
            return IsFinite(v) && v > 0.0 && v <= 125.0;
        }

        // ---- LibreHardwareMonitorLib (bundled) --------------------------------------

        private sealed class CachedCpuSensors
        {
            public int SourceSensorCount;
            public string CpuName = "";
            public ISensor[] TempSensors = Array.Empty<ISensor>();   // Ordered descending by priority score
            public ISensor LoadTotalSensor;
            public ISensor[][] CoreLoadGroups = Array.Empty<ISensor[]>(); // Ordered by core index
            public ISensor[] ClockSensors = Array.Empty<ISensor>();
            public ISensor[] PowerSensors = Array.Empty<ISensor>();  // Ordered descending by ScoreCpuPowerName
        }

        private sealed class CachedGpuSensors
        {
            public int SourceSensorCount;
            public string GpuName = "";
            public ISensor TempCoreSensor;
            public ISensor[] TempFallbackSensors = Array.Empty<ISensor>();
            public ISensor HotSpotSensor;
            public ISensor LoadCoreSensor;
            public ISensor ClockCoreSensor;
            public ISensor ClockMemSensor;
            public ISensor[] PowerPrimarySensors = Array.Empty<ISensor>();
            public ISensor[] PowerFallbackSensors = Array.Empty<ISensor>();
            public ISensor[] FanRpmSensors = Array.Empty<ISensor>();
            public ISensor[] FanPctSensors = Array.Empty<ISensor>();
            public ISensor VramUsedSensor;
            public ISensor VramTotalSensor;
        }

        private sealed class CachedMemorySensors
        {
            public int SourceSensorCount;
            public ISensor LoadSensor;
            public ISensor UsedSensor;
            public ISensor AvailSensor;
        }

        private static readonly object LhmLock = new object();
        private static Computer _computer;
        private static IHardware _cachedCpu;
        private static IHardware _cachedGpu;
        private static IHardware _cachedMemory;
        private static CachedCpuSensors _cpuSensors;
        private static CachedGpuSensors _gpuSensors;
        private static CachedMemorySensors _memorySensors;
        private static long _lhmBackoffUntilMs;
        private static int _lhmConsecutiveErrors;

        private static void CloseComputerLocked()
        {
            _cachedCpu = null;
            _cachedGpu = null;
            _cachedMemory = null;
            _cpuSensors = null;
            _gpuSensors = null;
            _memorySensors = null;
            if (_computer != null)
            {
                try { _computer.Close(); } catch { }
                _computer = null;
            }
        }

        private static void UpdateHardwareTree(IHardware hardware)
        {
            if (hardware == null) return;
            hardware.Update();
            IHardware[] subs = hardware.SubHardware;
            if (subs != null)
            {
                for (int i = 0; i < subs.Length; i++)
                    UpdateHardwareTree(subs[i]);
            }
        }

        private static SensorReading ReadLhm(long nowMs)
        {
            SensorReading reading = new SensorReading();
            lock (LhmLock)
            {
                if (_computer == null)
                {
                    if (nowMs < _lhmBackoffUntilMs)
                        return reading;

                    try
                    {
                        if (LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled)
                            AppLogger.Info("Sensors", "PawnIO driver detected (v" + LibreHardwareMonitor.PawnIo.PawnIo.Version + ").");
                        else
                            AppLogger.Warn("Sensors", "PawnIO driver is not installed; CPU temperature/power sensors require PawnIO (https://pawnio.eu/).");
                    }
                    catch { }

                    Computer computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true };
                    try
                    {
                        computer.Open();
                        _computer = computer;
                        ResolveHardwareNodesLocked(computer);
                        _lhmConsecutiveErrors = 0;
                    }
                    catch (Exception ex)
                    {
                        try { computer.Close(); } catch { }
                        _lhmBackoffUntilMs = nowMs + LhmReopenBackoffMs;
                        AppLogger.Warn("Sensors", "LibreHardwareMonitor Computer.Open failed: " + ex.Message);
                        return reading;
                    }
                }

                try
                {
                    // Update ONLY the selected CPU, primary GPU, and physical memory nodes
                    // (avoids waking unused/sleeping discrete GPUs on hybrid-graphics laptops).
                    UpdateHardwareTree(_cachedCpu);
                    UpdateHardwareTree(_cachedGpu);
                    UpdateHardwareTree(_cachedMemory);

                    if (_cachedCpu != null) ReadCpu(_cachedCpu, reading);
                    if (_cachedGpu != null) ReadGpu(_cachedGpu, reading);
                    if (_cachedMemory != null) ReadMemory(_cachedMemory, reading);

                    reading.Available = reading.HasCpuTemp || reading.HasCpuLoad || reading.HasGpuTemp || reading.HasGpuLoad;
                    if (reading.Available)
                    {
                        reading.Source = "LibreHardwareMonitor";
                        _lhmConsecutiveErrors = 0;
                    }
                }
                catch (Exception ex)
                {
                    _lhmConsecutiveErrors++;
                    if (_lhmConsecutiveErrors >= 3)
                    {
                        AppLogger.Warn("Sensors", "LHM update failed repeatedly (" + ex.Message + "); scheduling reopen.");
                        CloseComputerLocked();
                        _lhmBackoffUntilMs = nowMs + LhmReopenBackoffMs;
                        _lhmConsecutiveErrors = 0;
                    }
                }
            }
            return reading;
        }

        private static void ResolveHardwareNodesLocked(Computer computer)
        {
            _cachedCpu = null;
            _cachedGpu = null;
            _cachedMemory = null;

            var gpus = new List<IHardware>();
            var memories = new List<IHardware>();
            foreach (IHardware h in computer.Hardware)
            {
                if (h.HardwareType == HardwareType.Cpu)
                {
                    if (_cachedCpu == null) _cachedCpu = h;
                }
                else if (h.HardwareType == HardwareType.Memory)
                {
                    memories.Add(h);
                }
                else if (h.HardwareType == HardwareType.GpuAmd || h.HardwareType == HardwareType.GpuNvidia || h.HardwareType == HardwareType.GpuIntel)
                {
                    gpus.Add(h);
                }
            }

            // One-time initial update on GPUs to identify VRAM sizes and pick primary discrete GPU.
            if (gpus.Count == 1)
            {
                _cachedGpu = gpus[0];
            }
            else if (gpus.Count > 1)
            {
                for (int i = 0; i < gpus.Count; i++)
                {
                    try { gpus[i].Update(); } catch { }
                }
                _cachedGpu = PickGpu(gpus);
            }

            // Pick the physical GenericMemory node (exposing Load "Memory") rather than Virtual Memory or DIMM SPD nodes.
            _cachedMemory = PickPhysicalMemory(memories);

            // Prime sensor lists once and cache resolved ISensor references to eliminate per-tick string/dictionary churn.
            if (_cachedCpu != null)
            {
                try { UpdateHardwareTree(_cachedCpu); } catch { }
                _cpuSensors = BuildCpuSensors(_cachedCpu);
            }
            if (_cachedGpu != null)
            {
                if (gpus.Count == 1) { try { UpdateHardwareTree(_cachedGpu); } catch { } }
                _gpuSensors = BuildGpuSensors(_cachedGpu);
            }
            if (_cachedMemory != null)
            {
                if (memories.Count == 1) { try { UpdateHardwareTree(_cachedMemory); } catch { } }
                _memorySensors = BuildMemorySensors(_cachedMemory);
            }
        }

        private static IHardware PickPhysicalMemory(List<IHardware> memories)
        {
            if (memories.Count == 0) return null;
            if (memories.Count == 1) return memories[0];

            IHardware fallback = null;
            for (int i = 0; i < memories.Count; i++)
            {
                IHardware m = memories[i];
                try { m.Update(); } catch { }
                string name = m.Name ?? "";
                bool isVirtual = name.IndexOf("virtual", StringComparison.OrdinalIgnoreCase) >= 0;

                bool hasMemLoad = false;
                foreach (ISensor s in m.Sensors)
                {
                    if (s.SensorType == SensorType.Load &&
                        string.Equals(s.Name, "Memory", StringComparison.OrdinalIgnoreCase))
                    {
                        hasMemLoad = true;
                        break;
                    }
                }
                if (hasMemLoad && !isVirtual) return m;
                if (hasMemLoad && fallback == null) fallback = m;
            }
            return fallback ?? memories[0];
        }

        internal static int ScoreCpuPowerName(string low)
        {
            if (string.IsNullOrEmpty(low)) return 0;
            if (low == "package" || low == "cpu package") return 3;
            if (low.Contains("package")) return 2;
            if (low.Contains("ppt")) return 1;
            return 0;
        }

        private static CachedCpuSensors BuildCpuSensors(IHardware cpu)
        {
            ISensor[] all = cpu.Sensors ?? Array.Empty<ISensor>();
            var cache = new CachedCpuSensors
            {
                SourceSensorCount = all.Length,
                CpuName = cpu.Name ?? ""
            };

            var temps = new List<KeyValuePair<int, ISensor>>();
            var coreMap = new Dictionary<int, List<ISensor>>();
            var clocks = new List<ISensor>();
            var powers = new List<KeyValuePair<int, ISensor>>();

            for (int i = 0; i < all.Length; i++)
            {
                ISensor s = all[i];
                string low = (s.Name ?? "").ToLowerInvariant();
                switch (s.SensorType)
                {
                    case SensorType.Temperature:
                        if (low.Contains("distance") || low.Contains("tjmax")) break;
                        int sc = (low.Contains("tctl") || low.Contains("tdie")) ? (low.Contains("ccd") ? 3 : 4)
                            : (low.Contains("package") ? 3
                            : (low.Contains("core average") ? 2
                            : (low.Contains("ccd") ? 0 : 1)));
                        temps.Add(new KeyValuePair<int, ISensor>(sc, s));
                        break;
                    case SensorType.Load:
                        if (low == "cpu total")
                        {
                            cache.LoadTotalSensor = s;
                        }
                        else
                        {
                            int idx = CoreIndex(s.Name);
                            if (idx >= 0)
                            {
                                List<ISensor> list;
                                if (!coreMap.TryGetValue(idx, out list))
                                {
                                    list = new List<ISensor>(2);
                                    coreMap[idx] = list;
                                }
                                list.Add(s);
                            }
                        }
                        break;
                    case SensorType.Clock:
                        if ((low.Contains("core") || low.Contains("ccd") || low.Contains("effective")) && !low.Contains("bus"))
                            clocks.Add(s);
                        break;
                    case SensorType.Power:
                        int psc = ScoreCpuPowerName(low);
                        if (psc > 0)
                            powers.Add(new KeyValuePair<int, ISensor>(psc, s));
                        break;
                }
            }

            temps.Sort((a, b) => b.Key.CompareTo(a.Key));
            cache.TempSensors = new ISensor[temps.Count];
            for (int i = 0; i < temps.Count; i++) cache.TempSensors[i] = temps[i].Value;

            powers.Sort((a, b) => b.Key.CompareTo(a.Key));
            cache.PowerSensors = new ISensor[powers.Count];
            for (int i = 0; i < powers.Count; i++) cache.PowerSensors[i] = powers[i].Value;

            cache.ClockSensors = clocks.ToArray();

            if (coreMap.Count > 0)
            {
                var keys = new List<int>(coreMap.Keys);
                keys.Sort();
                var groups = new ISensor[keys.Count][];
                for (int i = 0; i < keys.Count; i++)
                    groups[i] = coreMap[keys[i]].ToArray();
                cache.CoreLoadGroups = groups;
            }

            return cache;
        }

        private static CachedGpuSensors BuildGpuSensors(IHardware gpu)
        {
            ISensor[] all = gpu.Sensors ?? Array.Empty<ISensor>();
            var cache = new CachedGpuSensors
            {
                SourceSensorCount = all.Length,
                GpuName = gpu.Name ?? ""
            };

            var tempFallbacks = new List<ISensor>();
            var powerPrimary = new List<ISensor>();
            var powerFallback = new List<ISensor>();
            var fanRpm = new List<ISensor>();
            var fanPct = new List<ISensor>();

            for (int i = 0; i < all.Length; i++)
            {
                ISensor s = all[i];
                string low = (s.Name ?? "").ToLowerInvariant();
                switch (s.SensorType)
                {
                    case SensorType.Temperature:
                        if (low == "gpu core") cache.TempCoreSensor = s;
                        else if (low.Contains("hot spot") || low.Contains("hotspot")) cache.HotSpotSensor = s;
                        else tempFallbacks.Add(s);
                        break;
                    case SensorType.Load:
                        if (low == "gpu core") cache.LoadCoreSensor = s;
                        break;
                    case SensorType.Clock:
                        if (low == "gpu core") cache.ClockCoreSensor = s;
                        else if (low.Contains("memory")) cache.ClockMemSensor = s;
                        break;
                    case SensorType.Power:
                        if (low.Contains("package") || low.Contains("ppt") || low == "gpu power") powerPrimary.Add(s);
                        else if (low.Contains("gpu")) powerFallback.Add(s);
                        break;
                    case SensorType.Fan:
                        if (low.Contains("fan")) fanRpm.Add(s);
                        break;
                    case SensorType.Control:
                        if (low.Contains("fan")) fanPct.Add(s);
                        break;
                    case SensorType.SmallData:
                        if (low == "gpu memory used") cache.VramUsedSensor = s;
                        else if (low == "gpu memory total") cache.VramTotalSensor = s;
                        break;
                }
            }

            cache.TempFallbackSensors = tempFallbacks.ToArray();
            cache.PowerPrimarySensors = powerPrimary.ToArray();
            cache.PowerFallbackSensors = powerFallback.ToArray();
            cache.FanRpmSensors = fanRpm.ToArray();
            cache.FanPctSensors = fanPct.ToArray();
            return cache;
        }

        private static CachedMemorySensors BuildMemorySensors(IHardware mem)
        {
            ISensor[] all = mem.Sensors ?? Array.Empty<ISensor>();
            var cache = new CachedMemorySensors { SourceSensorCount = all.Length };
            for (int i = 0; i < all.Length; i++)
            {
                ISensor s = all[i];
                string low = (s.Name ?? "").ToLowerInvariant();
                if (s.SensorType == SensorType.Load && low == "memory") cache.LoadSensor = s;
                else if (s.SensorType == SensorType.Data && low == "memory used") cache.UsedSensor = s;
                else if (s.SensorType == SensorType.Data && low == "memory available") cache.AvailSensor = s;
            }
            return cache;
        }

        private static void ReadCpu(IHardware cpu, SensorReading r)
        {
            ISensor[] current = cpu.Sensors;
            int count = current != null ? current.Length : 0;
            if (_cpuSensors == null || _cpuSensors.SourceSensorCount != count)
                _cpuSensors = BuildCpuSensors(cpu);

            CachedCpuSensors c = _cpuSensors;
            r.CpuName = c.CpuName;

            for (int i = 0; i < c.TempSensors.Length; i++)
            {
                float? raw = c.TempSensors[i].Value;
                if (raw.HasValue && IsValidTemp(raw.Value))
                {
                    r.HasCpuTemp = true;
                    r.CpuTempC = raw.Value;
                    break;
                }
            }

            if (c.LoadTotalSensor != null)
            {
                float? raw = c.LoadTotalSensor.Value;
                if (raw.HasValue && IsFinite(raw.Value))
                {
                    r.HasCpuLoad = true;
                    r.CpuLoad = raw.Value;
                }
            }

            double maxClock = double.NaN;
            for (int i = 0; i < c.ClockSensors.Length; i++)
            {
                float? raw = c.ClockSensors[i].Value;
                if (raw.HasValue && IsFinite(raw.Value) && raw.Value > 0)
                {
                    if (double.IsNaN(maxClock) || raw.Value > maxClock) maxClock = raw.Value;
                }
            }
            if (!double.IsNaN(maxClock)) { r.HasCpuClock = true; r.CpuClockMhz = maxClock; }

            for (int i = 0; i < c.PowerSensors.Length; i++)
            {
                float? raw = c.PowerSensors[i].Value;
                if (raw.HasValue && IsFinite(raw.Value))
                {
                    r.HasCpuPower = true;
                    r.CpuPowerW = raw.Value;
                    break;
                }
            }

            if (c.CoreLoadGroups.Length > 0)
            {
                double[] arr = new double[c.CoreLoadGroups.Length];
                bool anyCore = false;
                for (int i = 0; i < c.CoreLoadGroups.Length; i++)
                {
                    ISensor[] grp = c.CoreLoadGroups[i];
                    double sum = 0;
                    int cnt = 0;
                    for (int j = 0; j < grp.Length; j++)
                    {
                        float? raw = grp[j].Value;
                        if (raw.HasValue && IsFinite(raw.Value))
                        {
                            sum += raw.Value;
                            cnt++;
                        }
                    }
                    if (cnt > 0)
                    {
                        arr[i] = sum / cnt;
                        anyCore = true;
                    }
                }
                if (anyCore) r.CpuCoreLoads = arr;
            }
        }

        // Among multiple GPUs (iGPU + dGPU), pick the discrete one: the largest VRAM.
        private static IHardware PickGpu(List<IHardware> gpus)
        {
            if (gpus.Count == 0) return null;
            if (gpus.Count == 1) return gpus[0];
            IHardware best = null; double bestVram = -1;
            foreach (IHardware g in gpus)
            {
                double vram = 0;
                foreach (ISensor s in g.Sensors)
                    if (s.SensorType == SensorType.SmallData && s.Value != null &&
                        string.Equals(s.Name, "GPU Memory Total", StringComparison.OrdinalIgnoreCase))
                        vram = (double)s.Value.Value;
                if (vram > bestVram) { bestVram = vram; best = g; }
            }
            return best ?? gpus[0];
        }

        private static void ReadGpu(IHardware gpu, SensorReading r)
        {
            ISensor[] current = gpu.Sensors;
            int count = current != null ? current.Length : 0;
            if (_gpuSensors == null || _gpuSensors.SourceSensorCount != count)
                _gpuSensors = BuildGpuSensors(gpu);

            CachedGpuSensors g = _gpuSensors;
            r.GpuName = g.GpuName;

            double temp = double.NaN;
            if (g.TempCoreSensor != null && g.TempCoreSensor.Value.HasValue && IsValidTemp(g.TempCoreSensor.Value.Value))
            {
                temp = g.TempCoreSensor.Value.Value;
            }
            else
            {
                for (int i = 0; i < g.TempFallbackSensors.Length; i++)
                {
                    float? raw = g.TempFallbackSensors[i].Value;
                    if (raw.HasValue && IsValidTemp(raw.Value)) { temp = raw.Value; break; }
                }
            }
            if (!double.IsNaN(temp)) { r.HasGpuTemp = true; r.GpuTempC = temp; }

            if (g.HotSpotSensor != null && g.HotSpotSensor.Value.HasValue && IsValidTemp(g.HotSpotSensor.Value.Value))
            {
                r.HasGpuHotSpot = true;
                r.GpuHotSpotC = g.HotSpotSensor.Value.Value;
            }

            if (g.LoadCoreSensor != null && g.LoadCoreSensor.Value.HasValue && IsFinite(g.LoadCoreSensor.Value.Value))
            {
                r.HasGpuLoad = true;
                r.GpuLoad = g.LoadCoreSensor.Value.Value;
            }

            if (g.ClockCoreSensor != null && g.ClockCoreSensor.Value.HasValue && IsFinite(g.ClockCoreSensor.Value.Value))
            {
                r.HasGpuClock = true;
                r.GpuClockMhz = g.ClockCoreSensor.Value.Value;
            }

            if (g.ClockMemSensor != null && g.ClockMemSensor.Value.HasValue && IsFinite(g.ClockMemSensor.Value.Value))
            {
                r.HasGpuMemClock = true;
                r.GpuMemClockMhz = g.ClockMemSensor.Value.Value;
            }

            double power = double.NaN;
            for (int i = 0; i < g.PowerPrimarySensors.Length; i++)
            {
                float? raw = g.PowerPrimarySensors[i].Value;
                if (raw.HasValue && IsFinite(raw.Value) && (double.IsNaN(power) || raw.Value > power))
                    power = raw.Value;
            }
            if (double.IsNaN(power))
            {
                for (int i = 0; i < g.PowerFallbackSensors.Length; i++)
                {
                    float? raw = g.PowerFallbackSensors[i].Value;
                    if (raw.HasValue && IsFinite(raw.Value)) { power = raw.Value; break; }
                }
            }
            if (!double.IsNaN(power)) { r.HasGpuPower = true; r.GpuPowerW = power; }

            for (int i = 0; i < g.FanRpmSensors.Length; i++)
            {
                float? raw = g.FanRpmSensors[i].Value;
                if (raw.HasValue && IsFinite(raw.Value) && (!r.HasGpuFan || raw.Value > r.GpuFanRpm))
                {
                    r.HasGpuFan = true;
                    r.GpuFanRpm = raw.Value;
                }
            }

            for (int i = 0; i < g.FanPctSensors.Length; i++)
            {
                float? raw = g.FanPctSensors[i].Value;
                if (raw.HasValue && IsFinite(raw.Value) && (!r.HasGpuFanPct || raw.Value > r.GpuFanPct))
                {
                    r.HasGpuFanPct = true;
                    r.GpuFanPct = raw.Value;
                }
            }

            if (g.VramUsedSensor != null && g.VramTotalSensor != null &&
                g.VramUsedSensor.Value.HasValue && g.VramTotalSensor.Value.HasValue)
            {
                double vramUsed = g.VramUsedSensor.Value.Value;
                double vramTotal = g.VramTotalSensor.Value.Value;
                if (IsFinite(vramUsed) && IsFinite(vramTotal) && vramTotal > 0)
                {
                    r.HasGpuVram = true;
                    r.GpuVramUsedMb = vramUsed;
                    r.GpuVramTotalMb = vramTotal;
                }
            }
        }

        private static void ReadMemory(IHardware mem, SensorReading r)
        {
            ISensor[] current = mem.Sensors;
            int count = current != null ? current.Length : 0;
            if (_memorySensors == null || _memorySensors.SourceSensorCount != count)
                _memorySensors = BuildMemorySensors(mem);

            CachedMemorySensors m = _memorySensors;
            if (m.LoadSensor != null && m.LoadSensor.Value.HasValue && IsFinite(m.LoadSensor.Value.Value))
            {
                r.HasRamLoad = true;
                r.RamLoad = m.LoadSensor.Value.Value;
            }
            if (m.UsedSensor != null && m.UsedSensor.Value.HasValue && IsFinite(m.UsedSensor.Value.Value))
            {
                double used = m.UsedSensor.Value.Value;
                r.RamUsedGb = used;
                if (m.AvailSensor != null && m.AvailSensor.Value.HasValue && IsFinite(m.AvailSensor.Value.Value))
                    r.RamTotalGb = used + m.AvailSensor.Value.Value;
            }
        }

        private static int CoreIndex(string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            if (name.IndexOf("core", StringComparison.OrdinalIgnoreCase) < 0 ||
                name.IndexOf("max", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("average", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("total", StringComparison.OrdinalIgnoreCase) >= 0)
                return -1;
            int hash = name.IndexOf('#');
            if (hash < 0) return -1;
            int i = hash + 1;
            while (i < name.Length && char.IsWhiteSpace(name[i])) i++;
            int start = i;
            while (i < name.Length && name[i] >= '0' && name[i] <= '9') i++;
            if (i == start) return -1;
            int n;
            if (!int.TryParse(name.Substring(start, i - start), out n)) return -1;
            // Distinguish Intel hybrid E-Cores from P-Cores so they don't collide on index #1.
            if (name.IndexOf("e-core", StringComparison.OrdinalIgnoreCase) >= 0)
                return 1000 + n;
            return n;
        }

        // ---- HWiNFO shared memory (HWiNFO_SENS_SM2) — temp/load fallback ------------

        private const int HeaderReadingOffset = 32;
        private const int HeaderReadingSize = 36;
        private const int HeaderReadingCount = 40;
        private const int ReadType = 0;
        private const int ReadLabelUser = 140;
        private const int ReadValue = 284;

        private static SensorReading ReadHwInfo()
        {
            SensorReading reading = new SensorReading();
            MemoryMappedFile mmf = null;
            MemoryMappedViewAccessor view = null;
            try
            {
                mmf = MemoryMappedFile.OpenExisting("Global\\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read);
                view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                if (view.Capacity < 44) return reading;

                uint readingOffset = view.ReadUInt32(HeaderReadingOffset);
                uint readingSize = view.ReadUInt32(HeaderReadingSize);
                uint readingCount = view.ReadUInt32(HeaderReadingCount);
                if (readingSize < 292 || readingCount == 0 || readingCount > 100000) return reading;

                double cpuTemp = double.NaN, gpuTemp = double.NaN, cpuLoad = double.NaN, gpuLoad = double.NaN;
                byte[] labelBuffer = new byte[128];

                for (uint i = 0; i < readingCount; i++)
                {
                    long basePos = readingOffset + (long)i * readingSize;
                    if (basePos + readingSize > view.Capacity) break;

                    uint type = view.ReadUInt32(basePos + ReadType);
                    if (type != 1 && type != 7) continue;

                    double value = view.ReadDouble(basePos + ReadValue);
                    if (!IsFinite(value)) continue;
                    if (type == 1 && !IsValidTemp(value)) continue;

                    view.ReadArray(basePos + ReadLabelUser, labelBuffer, 0, 128);
                    string label = AsciiZ(labelBuffer);
                    string lower = label.ToLowerInvariant();

                    if (type == 1)
                    {
                        if (IsCpu(lower) && PreferTempLower(lower, cpuTemp)) cpuTemp = value;
                        else if (IsGpu(lower) && PreferTempLower(lower, gpuTemp)) gpuTemp = value;
                    }
                    else
                    {
                        if (IsCpuLoad(lower) && double.IsNaN(cpuLoad)) cpuLoad = value;
                        else if (IsGpu(lower) && (lower.Contains("core") || lower.Contains("d3d") || double.IsNaN(gpuLoad))) gpuLoad = value;
                    }
                }

                Fill(reading, "HWiNFO", cpuTemp, gpuTemp, cpuLoad, gpuLoad);
                return reading;
            }
            catch { return reading; }
            finally
            {
                if (view != null) view.Dispose();
                if (mmf != null) mmf.Dispose();
            }
        }

        private static bool PreferTempLower(string lower, double current)
        {
            if (double.IsNaN(current)) return true;
            return lower.Contains("tctl") || lower.Contains("tdie") || lower.Contains("package") ||
                   lower.Contains("gpu temperature") || lower.Contains("edge");
        }

        private static bool IsCpu(string lower)
        {
            return lower.Contains("cpu") && !lower.Contains("gpu") && !lower.Contains("vrm") &&
                   !lower.Contains("chipset") && !lower.Contains("socket");
        }

        private static bool IsCpuLoad(string lower)
        {
            return lower.Contains("cpu") && (lower.Contains("total") || lower.Contains("usage")) && !lower.Contains("gpu");
        }

        private static bool IsGpu(string lower) { return lower.Contains("gpu"); }

        // ---- LibreHardwareMonitor / OpenHardwareMonitor (WMI) — temp fallback -------

        private static SensorReading ReadWmi(string scope, string sourceName)
        {
            SensorReading reading = new SensorReading();
            try
            {
                double cpuTemp = double.NaN, gpuTemp = double.NaN;
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(scope,
                    "SELECT Name, Identifier, Value FROM Sensor WHERE SensorType = 'Temperature'"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementBaseObject mo in results)
                    {
                        using (mo)
                        {
                            string id = (Convert.ToString(mo["Identifier"]) ?? "").ToLowerInvariant();
                            string nameLower = (Convert.ToString(mo["Name"]) ?? "").ToLowerInvariant();
                            double value = ToDouble(mo["Value"]);
                            if (!IsValidTemp(value)) continue;
                            if (id.Contains("cpu") && (double.IsNaN(cpuTemp) || PreferTempLower(nameLower, cpuTemp))) cpuTemp = value;
                            else if (id.Contains("gpu") && (double.IsNaN(gpuTemp) || PreferTempLower(nameLower, gpuTemp))) gpuTemp = value;
                        }
                    }
                }

                Fill(reading, sourceName, cpuTemp, gpuTemp, double.NaN, double.NaN);
                return reading;
            }
            catch { return reading; }
        }

        private static void Fill(SensorReading reading, string source, double cpuTemp, double gpuTemp, double cpuLoad, double gpuLoad)
        {
            if (!double.IsNaN(cpuTemp)) { reading.HasCpuTemp = true; reading.CpuTempC = cpuTemp; }
            if (!double.IsNaN(gpuTemp)) { reading.HasGpuTemp = true; reading.GpuTempC = gpuTemp; }
            if (!double.IsNaN(cpuLoad)) { reading.HasCpuLoad = true; reading.CpuLoad = cpuLoad; }
            if (!double.IsNaN(gpuLoad)) { reading.HasGpuLoad = true; reading.GpuLoad = gpuLoad; }
            reading.Available = reading.HasCpuTemp || reading.HasGpuTemp || reading.HasCpuLoad || reading.HasGpuLoad;
            if (reading.Available) reading.Source = source;
        }

        private static double ToDouble(object value)
        {
            try { return value == null ? double.NaN : Convert.ToDouble(value); }
            catch { return double.NaN; }
        }

        private static string AsciiZ(byte[] buffer)
        {
            int length = 0;
            while (length < buffer.Length && buffer[length] != 0) length++;
            return Encoding.ASCII.GetString(buffer, 0, length);
        }
    }
}
