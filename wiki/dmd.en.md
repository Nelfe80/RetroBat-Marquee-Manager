# DMD and ZeDMD

MarqueeManager drives a **physical DMD** (ZeDMD and compatibles) through the private DLLs in `tools\dmd` and `tools\zedmd`, and uses `dmdext` only to pass through compatible video media.

!!! tip "Build the DMD"
    To build an LED-panel DMD (assembly, HUB75 wiring, power, ZeDMD flashing), see [Hardware](materiel.md#build-a-zedmd-dmd-128-32).

## Enabling the DMD

In `config.ini`, section `[DMD]`: activation, model, resolution and port. For a standard ZeDMD:

```ini
[DMD]
Enabled=true
Model=zedmd
Width=128
Height=32
ZeDmdPort=
OptimizeZeDmd=true
```

An empty `ZeDmdPort=` lets auto-detection do its job; setting `COMx` speeds up startup if you know the port.

## ZeDMD optimization

With `OptimizeZeDmd=true`, MarqueeManager prepares the panel before opening it: firmware and panel-size read, USB/refresh/brightness calibration when needed, settings saved only if something changed. Related settings:

| Key | Neutral value | Effect |
|---|---|---|
| `Brightness` | `-1` | Leaves firmware brightness untouched |
| `UsbPackageSize` | `0` | Auto: 512 at 128×32, 1024 in HD |
| `PanelMinRefreshRate` | `0` | Leaves minimum refresh rate untouched |

## Crisp rendering at 128×32

MarqueeManager always renders at `Width`×`Height`. Media already at 128×32 display pixel-perfect; others are resized with nearest-neighbor filtering (no blur, but native remains best).

!!! tip "The best setting: generate at the right size"
    On the APIExpose side, request DMDs generated at 128×32:

    ```text
    global.apiexpose.marquee_manager.dmd_autogen_profile=128x32
    ```

    After changing the profile, delete the old 256×64 `generated-dmd.png` / `generated-system-dmd.png` files so APIExpose regenerates them.

## The display rotation

The DMD alternates blocks by clear priority: **notification > challenge/leaderboard > timer/score > RA state > MAME `.lay` > base media**. A persistent block stays readable at least 3 seconds (`MinimumBlockDisplayMs=3000`); a notification is locked for its whole duration, then persistent values return.

Up to two active challenge/leaderboard badges sit on the right side of the panel.

## Pinballs: handing over

Pinball games drive their own DMD. The `ActiveSystemsDMD` list triggers the "external control" mode:

```ini
ActiveSystemsDMD=fpinball,pinballfx,pinballfx2,pinballfx3,pinballfm,vpinball,zaccariapinball
```

When a game from these systems starts, MarqueeManager releases the DMD (and only stops the `dmdext` processes it launched itself), then takes over again at the end of the game.

## MAME `.lay`

`.lay` views never release the physical DMD: the `DMD_Only` view is rendered offscreen and sent to the DMD like any other media. Only `ActiveSystemsDMD` grants external control.

## Personal DMD media (2.10.2)

Use the plugin folder `RetroBat\plugins\MarqueeManager\media\dmd\user\<system>`.
Match the ROM filename without its extension: for `roms\mame\jackrabt.zip`, drop
`media\dmd\user\mame\jackrabt.gif`. Prefer native 128×32 assets for a standard ZeDMD.
GIF, MP4, WebM, MKV, AVI, MOV, PNG, JPG and WebP are supported; animations and
videos precede still images in the same folder. Legacy `media\dmds\user` folders
are still read without migration or deletion. The exact frontend takes precedence
over shared `arcade` and arcade game aliases; system artwork is kept separate.

The DMD first considers game-owned media in the configured chain, then the game's
marquee, wheel or logo, including conventional ES filenames and local gamelist.xml references.
With no usable game visual, the physical DMD shows the selected game's name.
The Diagnostics page also reports explicitly disabled APIExpose settings and
DMD generation profiles that differ from the panel resolution.

## Screensaver (2.10.3)

Install ES scripts via the installer or install-es-start-hook.bat. Enable attract mode in Physical DMD, save and restart MarqueeManager. Disabled by default. No APIExpose upgrade required.

- Native keeps USB open for GIF, PNG and JPG. Put files directly in `media\dmd\attract` or select a folder. Shuffle or sort by name, 1–3600 seconds per item. An empty folder keeps navigation visible. Disable any previous player and scripts that terminate MarqueeManager.
- External releases the panel. Wait asynchronously with a timeout for `emulationstation\.emulationstation\scripts\MarqueeManager.attract.ready` before starting your own player. Stop it and release the port when the marker disappears. Leave MarqueeManager running. Reopening USB may show the hardware logo.
