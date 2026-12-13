# Third-party notices

LCD Fusion redistributes the following components unmodified. Each component remains
under its own license; the full texts are in the `licenses/` folder.

## LibreHardwareMonitorLib 0.9.6 — MPL-2.0
Used for CPU/GPU sensor readings (uses the signed PawnIO driver instead of WinRing0).
- Source: https://github.com/LibreHardwareMonitor/LibreHardwareMonitor
- License: Mozilla Public License 2.0 — `licenses/MPL-2.0.txt`
- Per MPL-2.0, the corresponding source for this binary is available at the URL above.

## HidSharp 2.6.4 — Apache-2.0
Dependency of LibreHardwareMonitorLib (HID access).
- Source: https://github.com/IntergatedCircuits/HidSharp · https://www.zer7.com/software/hidsharp
- License: Apache License 2.0 — `licenses/Apache-2.0.txt`

## LibUsbDotNet 2.2.29 — LGPL-3.0
Used for the Valkyrie/Thermalright USB transport.
- Source: https://github.com/LibUsbDotNet/LibUsbDotNet/tree/5dd91a2fda393cf11db2072f2b45c3aee2750388
- License: GNU Lesser General Public License 3.0 — `licenses/LGPL-3.0.txt`

## System.Drawing.Common 8.0.11 — MIT
Microsoft .NET package used for GDI+ bitmap composition, dashboard rendering, and JPEG encoding.
- Source: https://github.com/dotnet/winforms · https://dot.net/
- License: MIT License (Copyright (c) .NET Foundation and Contributors)

## System.IO.Ports 10.0.3 — MIT
Microsoft .NET package used for USB-serial LCD display transports (and by LibreHardwareMonitorLib).
- Source: https://github.com/dotnet/runtime · https://dot.net/
- License: MIT License (Copyright (c) .NET Foundation and Contributors)

## System.Management 10.0.2 — MIT
Microsoft .NET package used for Windows PnP device enumeration and WMI sensor fallback (and by LibreHardwareMonitorLib).
- Source: https://github.com/dotnet/runtime · https://dot.net/
- License: MIT License (Copyright (c) .NET Foundation and Contributors)

### MIT License (Microsoft .NET Packages)
Copyright (c) .NET Foundation and Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
