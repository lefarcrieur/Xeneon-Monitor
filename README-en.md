# Xeneon Monitor — dashboard for the Corsair Xeneon Edge 14.5"

A dashboard that fills the screen of a Corsair Xeneon Edge (2560 × 720). It reads
your machine's sensors and lays them out on a single band, with no scrolling:
processor, graphics card, memory, network, latency and game performance.

Written for Windows, with an NVIDIA card and an AMD processor. The app adapts
and shows what it finds: on other hardware, some rows are simply left out
rather than filled with invented values.

## What it shows

**Machine** — configuration, uptime, the hungriest processes, and an overall
verdict summarising any thresholds crossed.

**Game performance** — frame rate up front, with 1% and 0.1% lows (the micro
stutters), frame time and frames per watt.

**Processor** — load, clock, power draw and die temperature.

**Graphics card** — load, power against its limit, VRAM, clock, and the core
and GDDR memory temperatures.

**Memory** — usage, swap and DIMM temperature.

**Network** — interface, address, gateway, DNS, connections, packet loss and
live throughput.

**Latency** — ping to four servers, with a graduated bar.

Every reading has its own thresholds: green below, amber approaching, red
beyond. The exact values live in `monitor.py` and are easy to change.

## Requirements

Three things, installed once.

**Python 3.10 or newer**, from [python.org](https://www.python.org/downloads/).
During setup, **tick "Add python.exe to PATH"** — without it, nothing will work.

**The Python libraries**, in a command prompt opened in the project folder:

```bat
pip install -r requirements.txt
```

**LibreHardwareMonitor**, from its GitHub page. It is what provides
temperatures and power draw. Put `LibreHardwareMonitor.exe` in this folder.

## Setting up LibreHardwareMonitor

This step is essential: without it, temperatures stay empty.

1. Run LibreHardwareMonitor **as administrator** (right-click → Run as
   administrator).
2. Menu `Options` → `Remote Web Server` → `Interface / Port`.
3. Choose the **`0.0.0.0`** interface and port **8085**.
4. Confirm, then go back to `Options` → `Remote Web Server` → **`Run`**.

That last point matters: the web server does not start on its own when the
program opens. `monitor.py` tries to start it for you, but if temperatures stay
empty, that `Run` is what needs doing again.

**To check**: `http://127.0.0.1:8085/data.json` must show text in your browser.

## Running it

Double-click **`launch.vbs`**. It starts LibreHardwareMonitor, the monitoring
server and the display window, with no console window appearing.

For a handier launch, right-click `launch.vbs` → `Send to` → `Desktop (create
shortcut)`, then rename that shortcut.

**To stop everything**: the button at the top right of the screen, or
`stop.bat`.

## Changing the interface colour

The palette button, top right, opens a set of shades: seven ready-made colours,
or any hex code. Your choice is saved and reused next time.

Threshold colours — green, amber, red — do not follow this setting: they keep
their warning meaning.

## Display

The app looks for a **2560 × 720** screen and takes it over full screen, with no
frame. If it cannot find one, it uses the primary screen full screen.

## Files

| File | Role |
|---|---|
| `monitor.py` | The server: reads sensors, exposes `/stats` |
| `viewer.py` | The display window (pywebview / WebView2) |
| `index.html` | The interface |
| `launch.vbs` | The launcher, with no console |
| `stop.bat` | Stops everything |
| `requirements.txt` | Python dependencies |

## Settings

At the top of `monitor.py`:

```python
PING_TARGETS   # the servers pinged
PING_INTERVAL  # seconds between runs
SPEEDTEST_CMD  # real throughput test, off by default
PORT           # 8770 by default
```

## What may be missing

**Frame rate** needs Intel's
[PresentMon](https://github.com/GameTechDev/PresentMon). Download
`PresentMon-x.x.x-x64.exe` and drop it in this folder.

**12VHPWR connector voltage** is not exposed by any tool a script can reach —
neither LibreHardwareMonitor nor `nvidia-smi`. GPU-Z reads it, but does not
share it.

**DIMM power draw** does not exist on most kits, which only publish their
temperature.

## Troubleshooting

**No temperatures** → `http://127.0.0.1:8085/data.json` is not responding. Redo
`Options` → `Remote Web Server` → `Run`.

**The page shows dashes** → the server is stopped. Run `python monitor.py` in a
command prompt to see the error.

**Nothing starts** → open a command prompt in this folder and run:

```bat
python monitor.py
```

The exact error will show up.

**The window does not open** → run `python viewer.py` the same way.

## Credits

This project stands on other people's work:

- [pywebview](https://pywebview.flowrl.com/) — WebView2 window (MIT licence)
- [psutil](https://github.com/giampaolo/psutil) — system readings (BSD licence)
- [screeninfo](https://github.com/rr-/screeninfo) — screen detection (MIT licence)
- [Chart.js](https://www.chartjs.org/) — charts (MIT licence)
- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) — sensors (MPL 2.0 licence)

## Licence

MIT — see the `LICENSE` file.
