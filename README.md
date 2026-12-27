# shoebox

Copy photos and videos from a USB-connected iPhone on Windows using **Windows Portable Devices** (WPD/PTP) - the same channel File Explorer uses - without the Photos app.

An iPhone does not mount as a drive letter. Shoebox uses WPD, stages each file under `%TEMP%`, verifies it, then moves it into your import folder. Only after that verification does it delete the item from the phone.

## Why?

Windows’ built-in **Scanner and Camera Wizard** was a relatively clean, mostly reliable importer, but it is being deprecated. Transfers sometimes corrupted or broke mid-run, and the device often would not appear until the cable was unplugged and plugged back in. Shoebox talks to the same WPD channel File Explorer uses and has been reliable without that dance.

It also cleans up after itself: matching `.AAE` sidecars are never copied, and after a verified media delete the sidecar is removed from the phone so useless edit metadata is not left behind. WebP files are imported and converted to JPEG so the archive stays in a widely usable still format.

## Download / run

Grab the latest release asset from [Releases](https://github.com/mike503/shoebox/releases) — named `shoebox-<version>-win-x64.exe` (self-contained; no separate .NET install).

Or build locally:

```bat
dotnet publish -c Release -o publish
```

Then run the release binary (or `publish\shoebox.exe` after a local build):

```bat
shoebox-<version>-win-x64.exe devices
shoebox-<version>-win-x64.exe transfer --dest "C:\Users\Default User\Pictures\Shoebox"
shoebox-<version>-win-x64.exe transfer --dest "C:\Users\Default User\Pictures\Shoebox" --dry-run -v
shoebox-<version>-win-x64.exe transfer --dest "C:\Users\Default User\Pictures\Shoebox" --no-delete
```

Running with no command prints usage. After `transfer` or `devices`, the program waits for Enter so the window stays open; pass `--non-interactive` for scripts/CI.

Pushing a tag `v*` that matches `<Version>` in `Shoebox.csproj` publishes a GitHub Release with that asset. Every push also uploads the same file as a workflow artifact.

### Prerequisites

- Windows 10/11 x64
- USB cable; unlock the iPhone and tap **Trust**
- To build: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## Commands

| Command | Meaning |
|---|---|
| `transfer` | Import from the phone |
| `devices` | List portable devices Windows can see |

## Options

| Option | Meaning |
|---|---|
| `--dest`, `-o <path>` | Import folder (default: `%USERPROFILE%\Pictures\Shoebox`) |
| `--device`, `-d <name>` | Substring match if multiple Apple devices are connected |
| `--ext <list>` | Comma-separated extensions (default: `jpg,jpeg,heic,heif,png,dng,webp,mov,mp4,m4v`) |
| `--no-delete` | Leave originals on the phone |
| `--no-rotate` | Skip lossless JPEG rotation |
| `--dry-run` | Show what would happen; write and delete nothing |
| `--verbose`, `-v` | Extra logging |
| `--non-interactive` | Do not wait for Enter after the run |
| `--version` | Print version |

## Output layout

```
{import folder}/yyyy-mm-dd/yyyy-mm-dd-hhiiss-<crc32>.ext
```

- Day folder and filename use **date taken** (fallback: **date modified**)
- Names are lowercase, including the extension
- `<crc32>` is an 8-digit hex CRC-32 of the verified local bytes; the same content maps to the same path and is skipped on re-import
- `.AAE` sidecars are never copied; after a verified media delete, the matching `.AAE` is removed from the phone
- `.webp` files are converted to `.jpg` on import (transparency flattened onto white)

## Progress

- Scanning: `Found 12 files...` updates in place
- Importing: a live line per file with overall percent, current step, bar, size, speed and ETA, then a result line
  `[11/215 34%] IMG_0412.MOV  copying [########------------]  42% 512.0 MB/1.19 GB  38.1 MB/s  ETA 0:18`
- If no bytes arrive for 3 seconds the line says `no data for m:ss` and keeps counting
- When output is redirected, only the result lines are printed

## Integrity

1. Download to `%TEMP%`
2. Check size and content type; read the entire file
3. Convert WebP → JPEG when needed; optionally lossless-rotate JPEGs (`jpegtran`; may trim a few edge pixels when required for MCU alignment)
4. Name with CRC-32; skip if that path already exists
5. Move into the import folder and verify again
6. Delete that item from the phone only after verification succeeds

On failure, the item stays on the phone and other files continue.

## Development

```bat
dotnet run -- devices --non-interactive
dotnet run -- transfer --dest "C:\Users\Default User\Pictures\Shoebox" --dry-run --non-interactive
dotnet run -- self-check
dotnet publish -c Release -o publish
```

`tools/jpegtran.exe` is embedded into the published binary and must remain in the repository for builds to succeed.
