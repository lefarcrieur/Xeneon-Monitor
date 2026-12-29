# Xeneon Monitor — dashboard for the Corsair Xeneon Edge 14.5"

A Windows application that fills the screen of a Corsair Xeneon Edge
(2560 × 720) with your machine's readings. Everything fits on a single band,
with no scrolling: processor, graphics card, memory, network, latency and game
performance.

A self-contained .NET 8 application: no script, no server, no console window.
You double-click, the screen lights up.

## What it shows

**Machine** — configuration, uptime, IP address, then an overall status that
summarises any thresholds crossed and lists the hungriest processes.

**Game performance** — frame rate up front, with 1% and 0.1% lows (the micro
stutters), frame time and frames per watt. The tile stays empty until a game is
actually running.

**Processor, Graphics card, Memory** — for each: a load ring with its threshold
zones, temperatures with their bars, and the readings (clock, power draw, VRAM,
swap).

**Network** — interface, address, gateway, DNS, connections, packet loss and
live throughput.

**Latency** — ping to four servers, with a graduated bar.

Every reading has its own thresholds: green below, amber approaching, red
beyond. Temperatures follow each component's own limits.

## Requirements

**Windows 10 or 11, 64-bit.** The application is self-contained: .NET does not
need to be installed.

**LibreHardwareMonitor**, installed once, from its GitHub page. It is what
provides temperatures and power draw: no Windows API exposes them without a
driver.

Run it **as administrator**, then in its menu:

1. `Options` → `Remote Web Server` → `Interface / Port`
2. choose the **`0.0.0.0`** interface and port **8085**
3. confirm, then go back to `Options` → `Remote Web Server` → **`Run`**

That last point matters: the web server does not start on its own when the
program opens. To check: `http://127.0.0.1:8085/data.json` must show text in
your browser.

## Installation

Unzip the archive wherever you like. It contains three files:

| File | Role |
|---|---|
| `XeneonMonitor.exe` | The application |
| `PresentMon-2.6.1-x64.exe` | Frame-rate measurement (see below) |
| `LICENSE-PresentMon.txt` | PresentMon's licence |

Then **run `XeneonMonitor.exe` as administrator** — right-click → `Run as
administrator`. Without those rights, Windows denies access to the system
counters and several readings stay empty.

For a handier launch, create a desktop shortcut, then in its properties
(`Shortcut` → `Advanced`) tick **"Run as administrator"**.

## The display

The application looks for a **2560 × 720** screen and takes it over full screen,
with no frame and no title bar. If it cannot find one, it uses the primary
screen, also full screen.

## Changing the colour

The palette button, top right, opens seven ready-made shades plus a field for
any hex code. Your choice is kept between launches, in
`%APPDATA%\XeneonMonitor\reglages.txt`.

Threshold colours — green, amber, red — do not follow this setting: they keep
their warning meaning.

The button beside it closes the application.

## PresentMon

The application embeds **PresentMon**, developed by Intel Corporation, under the
MIT licence. It is what measures frames per second: on Windows there is no other
reliable way to get a game's frame rate, and the 1% lows in particular.

PresentMon is redistributed as-is, unmodified. Its licence and the list of its
third-party components are in `LICENSE-PresentMon.txt`.

It is started automatically by the application, in the background, with no
window.

## What may be missing

**No temperatures** → LibreHardwareMonitor is not running, is not running as
administrator, or its web server has not been started. See the `Installation`
section.

**Frame rate stays empty in game** → the application does not have administrator
rights, or `PresentMon-2.6.1-x64.exe` is no longer beside it.

**The processor shows a temperature but no power draw** → some models do not
expose that reading; it will stay empty.

**12VHPWR connector voltage** is not exposed by any tool an application can
reach — neither LibreHardwareMonitor nor `nvidia-smi`. GPU-Z reads it, but does
not share it.

## Hardware

Written and tested on a Ryzen 7 9800X3D and an RTX 5090. Sensor reading
recognises the names LibreHardwareMonitor uses for AMD, Intel and NVIDIA: on
other configurations, the readings that exist are shown and the rest are simply
absent.

## Licence

MIT — see `LICENSE`. Copyright (c) 2026 Lefarcrieur.

This software embeds PresentMon (Intel Corporation), under the MIT licence —
see `LICENSE-PresentMon.txt`.
