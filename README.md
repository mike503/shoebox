# shoebox

Copy photos and videos from a USB-connected iPhone on Windows using **Windows Portable Devices** (WPD/PTP) — the same channel File Explorer uses — without the Photos app.

An iPhone does not mount as a drive letter. Shoebox uses WPD, stages each file under `%TEMP%`, verifies it, then moves it into your import folder. Only after that verification does it delete the item from the phone.

## Download / run

Build a self-contained Windows x64 executable (no separate .NET install required on the target machine):

```bat
dotnet publish -c Release -o publish
```

Then run:

```bat
publish\shoebox.exe --list-devices
publish\shoebox.exe --dest "C:\Users\Default User\Pictures\Shoebox"
publish\shoebox.exe --dest "C:\Users\Default User\Pictures\Shoebox" --dry-run -v
publish\shoebox.exe --dest "C:\Users\Default User\Pictures\Shoebox" --no-delete
```

GitHub Actions (`.github/workflows/build.yml`) produces the same artifact on every push.

### Prerequisites

- Windows 10/11 x64
- USB cable; unlock the iPhone and tap **Trust**
- To build: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## Options

| Option | Meaning |
|---|---|
| `--dest`, `-o <path>` | Import folder (default: `%USERPROFILE%\Pictures\Shoebox`) |
| `--list-devices` | List portable devices Windows can see |
| `--device`, `-d <name>` | Substring match if multiple Apple devices are connected |
| `--ext <list>` | Comma-separated extensions (default: `jpg,jpeg,heic,heif,png,dng,mov,mp4,m4v`) |
| `--no-delete` | Leave originals on the phone |
| `--no-rotate` | Skip lossless JPEG rotation |
| `--dry-run` | Show what would happen; write and delete nothing |
| `--verbose`, `-v` | Extra logging |
| `--version` | Print version |

## Output layout

```
{import folder}/yyyy-mm-dd/yyyy-mm-dd-hhiiss.ext
```

- Day folder and filename use **date taken** (fallback: **date modified**)
- Names are lowercase, including the extension
- Same-second collisions: `…-hhiiss-1.ext`, `…-hhiiss-2.ext`, …
- `.AAE` sidecars are never copied; after a verified media delete, the matching `.AAE` is removed from the phone

## Progress

- Scanning: `Found 12 files...` updates in place
- Importing: `[11/215] …` then a result line per file

## Integrity

1. Download to `%TEMP%`
2. Check size and content type; read the entire file
3. Optionally lossless-rotate JPEGs (`jpegtran`; may trim a few edge pixels when required for MCU alignment)
4. Move into the import folder and verify again
5. Delete that item from the phone only after verification succeeds

On failure, the item stays on the phone and other files continue.

## Development

```bat
dotnet run -- --list-devices
dotnet run -- --dest "C:\Users\Default User\Pictures\Shoebox" --dry-run
dotnet run -- self-check
dotnet publish -c Release -o publish
```

`tools/jpegtran.exe` is embedded into the published binary and must remain in the repository for builds to succeed.
