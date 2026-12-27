using System.Diagnostics;
using System.Globalization;
using System.IO.Hashing;
using System.Reflection;
using System.Text;
using MediaDevices;
using MetadataExtractor.Formats.Exif;
using SkiaSharp;

static class Program
{
    static readonly HashSet<string> DefaultExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".heic", ".heif", ".png", ".dng", ".webp",
        ".mov", ".mp4", ".m4v",
    };

    // 32x16 baseline JPEG used only by self-check.
    const string SampleJpegBase64 =
        "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAAQACADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD50rwKvfa8Cr9w+jL/AMzj/uB/7mP6N+kN/wAyr/uN/wC4gooor+4z+Oj/2Q==";

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            PrintHelp();
            return 1;
        }

        if (args.Any(IsHelp))
        {
            PrintHelp();
            return 0;
        }

        if (args.Any(IsVersion))
        {
            PrintVersion();
            return 0;
        }

        try
        {
            // Dev-only: keep a positional self-check for local testing.
            if (args is ["self-check"])
                return SelfCheck();

            var command = args[0];
            if (command.StartsWith('-'))
                return Fail("Missing command. Use: shoebox transfer ... or shoebox devices");

            var rest = args.AsSpan(1).ToArray();
            switch (command.ToLowerInvariant())
            {
                case "transfer":
                {
                    var options = ParseOptions(rest);
                    return RunWithPause(() => Import(options), options.NonInteractive);
                }
                case "devices":
                {
                    var options = ParseOptions(rest);
                    return RunWithPause(ListDevices, options.NonInteractive);
                }
                case "help":
                    PrintHelp();
                    return 0;
                case "version":
                    PrintVersion();
                    return 0;
                default:
                    return Fail($"Unknown command '{command}'.");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    static int RunWithPause(Func<int> action, bool nonInteractive)
    {
        var code = 1;
        try
        {
            code = action();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            code = 1;
        }
        finally
        {
            PauseIfInteractive(nonInteractive);
        }

        return code;
    }

    static void PauseIfInteractive(bool nonInteractive)
    {
        if (nonInteractive || Console.IsInputRedirected)
            return;

        Console.WriteLine();
        Console.Write("Press Enter to exit...");
        try { Console.ReadLine(); } catch { /* ignore */ }
    }

    static int ListDevices()
    {
        var devices = GetDevices();
        if (devices.Count == 0)
        {
            Console.WriteLine("No portable devices found. Unlock the iPhone, plug in USB, and tap Trust.");
            return 1;
        }

        Console.WriteLine($"Possible matching device(s) ({devices.Count}):");
        foreach (var device in devices)
        {
            var apple = LooksLikeIphone(device) ? "  [iphone-like]" : "";
            Console.WriteLine($"  - {device.FriendlyName} | {device.Description} | {device.DeviceId}{apple}");
        }

        return 0;
    }

    static int Import(Options options)
    {
        var devices = GetDevices();
        if (devices.Count == 0)
        {
            Console.WriteLine("No portable devices found. Unlock the iPhone, plug in USB, and tap Trust.");
            return 1;
        }

        var device = SelectDevice(devices, options.Device);
        if (device is null)
        {
            Console.WriteLine("No iPhone-like device matched. Run shoebox devices and pass --device \"Friendly Name\".");
            return 1;
        }

        Directory.CreateDirectory(options.Destination);

        Console.WriteLine($"Device: {device.FriendlyName}");
        Console.WriteLine($"Import folder: {options.Destination}");
        Console.WriteLine($"Delete after verified copy: {(options.DeleteFromDevice ? "yes" : "no")}");
        Console.WriteLine($"Rotate JPEG on import: {(options.NoRotate ? "no" : "yes (lossless)")}");
        if (options.DryRun)
            Console.WriteLine("Dry run - nothing will be written or deleted.");

        device.Connect(
            MediaDeviceAccess.GenericRead | MediaDeviceAccess.GenericWrite,
            MediaDeviceShare.Read | MediaDeviceShare.Write | MediaDeviceShare.Delete,
            enableCache: false);
        try
        {
            var scanRoots = FindScanRoots(device);
            if (scanRoots.Count == 0)
            {
                Console.WriteLine("Could not find Internal Storage on the device.");
                Console.WriteLine("Top-level entries:");
                foreach (var entry in SafeEnumerate(device, @"\"))
                    Console.WriteLine($"  {entry}");
                return 1;
            }

            foreach (var root in scanRoots)
                Console.WriteLine($"Scanning: {root}");

            var media = new List<MediaFileInfo>();
            var aaeByStem = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var skippedAae = 0;
            Progress.WriteInPlace("Found 0 files...");
            foreach (var root in scanRoots)
            {
                CollectMedia(device, root, 0, options, media, aaeByStem, ref skippedAae,
                    onMediaFound: count => Progress.WriteInPlace($"Found {count} files..."));
            }

            Progress.EndLine($"Found {media.Count} files.");

            media.Sort(static (a, b) =>
            {
                var cmp = DeviceSortDate(a).CompareTo(DeviceSortDate(b));
                return cmp != 0
                    ? cmp
                    : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            if (skippedAae > 0)
            {
                var aaeFate = options.DeleteFromDevice
                    ? "matching ones will be deleted from the phone when their photo/video is"
                    : "left on the phone (--no-delete)";
                Console.WriteLine($"Skipped {skippedAae} .AAE sidecar(s); {aaeFate}.");
            }

            var names = new NameAllocator(options.Destination);
            var copied = 0;
            var skipped = 0;
            var failed = 0;
            var deleted = 0;
            var failures = new List<string>();
            var warnedNonJpegRotate = false;
            var total = media.Count;
            var index = 0;
            var totalBytes = media.Sum(f => ToInt64(f.Length));
            var doneBytes = 0L;

            foreach (var file in media)
            {
                index++;
                var label = file.Name ?? file.FullName;
                var overall = totalBytes > 0 ? (int)(100.0 * doneBytes / totalBytes) : 0;
                doneBytes += ToInt64(file.Length);
                if (!options.DryRun)
                    Progress.StartItem($"[{index}/{total} {overall}%] {label}");
                try
                {
                    var outcome = ImportOne(device, file, options, names, aaeByStem, ref warnedNonJpegRotate);
                    Progress.ClearLine();
                    switch (outcome.Kind)
                    {
                        case ItemKind.Copied:
                            copied++;
                            if (outcome.Deleted)
                                deleted++;
                            break;
                        case ItemKind.Skipped:
                            skipped++;
                            if (outcome.Deleted)
                                deleted++;
                            break;
                        case ItemKind.Failed:
                            failed++;
                            failures.Add(outcome.Message);
                            break;
                    }

                    if (outcome.Problem)
                    {
                        failed++;
                        failures.Add(outcome.Message);
                    }

                    if (!string.IsNullOrWhiteSpace(outcome.Message) && outcome.Kind != ItemKind.Failed)
                        Console.WriteLine($"[{index}/{total}] {outcome.Message}");
                    else if (outcome.Kind == ItemKind.Failed)
                        Console.Error.WriteLine($"[{index}/{total}] {outcome.Message}");
                }
                catch (Exception ex)
                {
                    Progress.ClearLine();
                    failed++;
                    var line = $"FAIL  {file.Name}: {ex.Message} - left on phone";
                    failures.Add(line);
                    Console.Error.WriteLine($"[{index}/{total}] {line}");
                }
            }

            Console.WriteLine($"Done. copied={copied} skipped={skipped} deleted={deleted} failed={failed}");
            if (failures.Count > 0)
            {
                Console.Error.WriteLine("Failures (nothing was deleted for these):");
                foreach (var line in failures)
                    Console.Error.WriteLine("  " + line);
            }

            return failed > 0 ? 2 : 0;
        }
        finally
        {
            if (device.IsConnected)
                device.Disconnect();
        }
    }

    static ItemOutcome ImportOne(
        MediaDevice device,
        MediaFileInfo file,
        Options options,
        NameAllocator names,
        Dictionary<string, string> aaeByStem,
        ref bool warnedNonJpegRotate)
    {
        var sourceName = file.Name ?? file.FullName;
        var ext = Path.GetExtension(sourceName);
        var deviceSize = ToInt64(file.Length);
        var deleteAaeSidecar = options.DeleteFromDevice &&
                               !ext.Equals(".aae", StringComparison.OrdinalIgnoreCase);

        if (options.DryRun)
        {
            var approxTaken = AsDate(file.DateAuthored) ?? AsDate(file.LastWriteTime) ?? DateTime.Now;
            var previewExt = IsWebp(ext) ? ".jpg" : ext;
            var preview = names.PreviewPattern(approxTaken, previewExt);
            var convertNote = IsWebp(ext) ? " (webp->jpg)" : "";
            var aae = deleteAaeSidecar && aaeByStem.ContainsKey(StemKey(file.FullName))
                ? " and matching .AAE"
                : "";
            var deleteNote = options.DeleteFromDevice ? $" then delete from phone{aae}" : " (leave on phone)";
            return new ItemOutcome(
                ItemKind.Copied,
                $"would copy  {file.FullName} ({deviceSize} bytes) -> {preview}{convertNote}{deleteNote}",
                false);
        }

        if (deviceSize <= 0)
        {
            return new ItemOutcome(
                ItemKind.Failed,
                $"FAIL  {sourceName}: device did not report a size - not copied, not deleted",
                false);
        }

        // Stage under %TEMP% so cloud sync clients do not lock the file mid-verify.
        var partial = Path.Combine(Path.GetTempPath(), "shoebox-" + Guid.NewGuid().ToString("N") + ".partial");
        string? working = partial;
        // Phone delete is gated on this. It stays false until the final local path is fully verified.
        var safeToDeleteFromPhone = false;
        try
        {
            // The phone can take a while to send the first byte; the line keeps ticking meanwhile.
            Progress.SetPhase("copying", deviceSize);
            using (var output = File.Create(partial))
            using (var counter = new CountingStream(output, Progress.Report))
                device.DownloadFile(file.FullName, counter);
            Progress.SetPhase("saving", 0);
            TryFlushToDisk(partial);
            Progress.SetPhase("checking", deviceSize);
            if (!TryVerifyLocalBytes(partial, ext, expectedLength: deviceSize, out var downloadWhy, Progress.Report))
                return FailItem(sourceName, downloadWhy);

            var taken = ReadTakenDate(partial)
                ?? AsDate(file.LastWriteTime)
                ?? AsDate(file.DateAuthored)
                ?? AsDate(new FileInfo(partial).LastWriteTime);
            if (taken is null)
                return FailItem(sourceName, "could not determine a date for naming");

            var dateNote = "";
            if (ReadTakenDate(partial) is null)
            {
                if (AsDate(file.LastWriteTime) is not null)
                    dateNote = " (date modified)";
                else
                    dateNote = " (no taken/modified date; used file time)";
            }

            var outExt = ext;
            var convertNote = "";
            if (IsWebp(ext))
            {
                var converted = partial + ".conv.jpg";
                Progress.SetPhase("converting", 0);
                if (!TryConvertWebpToJpeg(partial, converted, out var convertError))
                {
                    try { File.Delete(converted); } catch { /* ignore */ }
                    return FailItem(sourceName, "webp->jpeg: " + convertError);
                }

                TryFlushToDisk(converted);
                if (!TryVerifyLocalBytes(converted, ".jpg", expectedLength: null, out var afterConvertWhy))
                {
                    try { File.Delete(converted); } catch { /* ignore */ }
                    return FailItem(sourceName, "after webp->jpeg: " + afterConvertWhy);
                }

                File.Delete(partial);
                working = converted;
                outExt = ".jpg";
                convertNote = " (webp->jpg)";
            }

            if (IsJpeg(outExt) && !options.NoRotate)
            {
                var orientation = ReadOrientation(working);
                if (orientation is >= 2 and <= 8)
                {
                    var rotated = working + ".rot.jpg";
                    Progress.SetPhase("rotating", 0);
                    if (TryLosslessRotate(working, rotated, orientation, out var rotateError, out var usedTrim))
                    {
                        if (usedTrim)
                            Progress.Log($"  rotated {sourceName} with a few edge pixels trimmed (needed for lossless JPEG rotate)");

                        TryFlushToDisk(rotated);
                        // Keep the original bytes until the rotated file itself verifies.
                        if (!TryVerifyLocalBytes(rotated, outExt, expectedLength: null, out var afterWhy))
                        {
                            try { File.Delete(rotated); } catch { /* ignore */ }
                            return FailItem(sourceName, "after rotate: " + afterWhy);
                        }

                        File.Delete(working);
                        working = rotated;
                    }
                    else
                    {
                        if (File.Exists(rotated))
                            File.Delete(rotated);
                        Progress.Log($"  rotate skipped for {sourceName}: {rotateError}. Kept original bytes.");
                    }
                }
            }
            else if (!options.NoRotate && IsStillImage(ext) && !warnedNonJpegRotate)
            {
                Progress.Log("  HEIC/PNG/DNG are copied unchanged (not re-encoded). WebP is converted to JPEG. Players that read orientation still display HEIC/PNG/DNG upright.");
                warnedNonJpegRotate = true;
            }

            var workingLength = new FileInfo(working).Length;
            Progress.SetPhase("checking", workingLength);
            if (!TryVerifyLocalBytes(working, outExt, expectedLength: null, out var workingWhy, Progress.Report))
                return FailItem(sourceName, workingWhy);

            var verifiedLength = new FileInfo(working).Length;
            Progress.SetPhase("hashing", verifiedLength);
            var crc32 = ComputeCrc32Hex(working, Progress.Report);
            var (folder, finalName, alreadyExists) = names.Resolve(taken.Value, outExt, crc32);
            var relative = Path.Combine(folder, finalName);
            if (alreadyExists)
            {
                return new ItemOutcome(
                    ItemKind.Skipped,
                    $"skip  {sourceName} -> {relative}{convertNote} (already exists)",
                    false);
            }

            var folderPath = Path.Combine(options.Destination, folder);
            Directory.CreateDirectory(folderPath);
            var finalPath = Path.Combine(folderPath, finalName);

            // A move to another drive is a full copy.
            Progress.SetPhase("moving", 0);
            try
            {
                MoveIntoPlace(working, finalPath);
                working = null;
            }
            catch (Exception ex)
            {
                return FailItem(sourceName, "could not place local file: " + ex.Message);
            }

            // Final path may be watched by cloud sync; use shared reads + retries, no exclusive lock.
            Progress.SetPhase("verifying", verifiedLength);
            if (!TryVerifyLocalBytes(finalPath, outExt, expectedLength: verifiedLength, out var finalWhy, Progress.Report))
                return FailItem(sourceName, "after move: " + finalWhy);

            safeToDeleteFromPhone = true;

            if (!options.DeleteFromDevice)
            {
                return new ItemOutcome(
                    ItemKind.Copied,
                    $"copy  {sourceName} -> {relative}{convertNote}{dateNote} (left on phone)",
                    false);
            }

            try
            {
                if (!safeToDeleteFromPhone)
                    return FailItem(sourceName, "internal error: delete attempted before local verification");

                Progress.SetPhase("deleting from phone", 0);
                var aaeNote = DeleteFromPhone(device, file, aaeByStem, deleteAaeSidecar);
                return new ItemOutcome(
                    ItemKind.Copied,
                    $"copy  {sourceName} -> {relative}{convertNote}{dateNote}; deleted from phone{aaeNote}",
                    true);
            }
            catch (Exception ex)
            {
                return new ItemOutcome(
                    ItemKind.Copied,
                    $"FAIL  {sourceName}: saved and verified as {relative}, but phone delete failed: {ex.Message}. Left on phone.",
                    false,
                    Problem: true);
            }
        }
        finally
        {
            if (working != null && File.Exists(working))
            {
                try { File.Delete(working); } catch { /* best effort */ }
            }
        }
    }

    static bool TryVerifyLocalBytes(string path, string ext, long? expectedLength, out string reason, Action<long>? onRead = null)
    {
        reason = "";
        Exception? last = null;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (!File.Exists(path))
                {
                    reason = "local file missing";
                    return false;
                }

                var info = new FileInfo(path);
                info.Refresh();
                if (info.Length <= 0)
                {
                    reason = "local file is empty";
                    return false;
                }

                if (expectedLength is long expected && info.Length != expected)
                {
                    reason = $"size mismatch (expected {expected}, local {info.Length})";
                    return false;
                }

                if (!ContentMatches(path, ext, out var contentWhy))
                {
                    reason = contentWhy;
                    return false;
                }

                if (!TryReadEntireFile(path, out var bytesRead, out var readWhy, onRead))
                {
                    if (IsSharingViolationMessage(readWhy))
                    {
                        last = new IOException(readWhy);
                        Thread.Sleep(50 * (attempt + 1));
                        continue;
                    }

                    reason = readWhy;
                    return false;
                }

                if (bytesRead != info.Length)
                {
                    reason = $"full read length mismatch (file {info.Length}, read {bytesRead})";
                    return false;
                }

                return true;
            }
            catch (Exception ex) when (IsSharingViolation(ex) && attempt < 7)
            {
                last = ex;
                Thread.Sleep(50 * (attempt + 1));
            }
            catch (Exception ex)
            {
                reason = "local verification failed: " + ex.Message;
                return false;
            }
        }

        reason = "local verification failed: " + (last?.Message ?? "sharing violation");
        return false;
    }

    static bool TryReadEntireFile(string path, out long bytesRead, out string reason, Action<long>? onRead = null)
    {
        bytesRead = 0;
        reason = "";
        try
        {
            var buffer = new byte[1024 * 1024];
            // ReadWrite share so cloud sync / indexers can hold the file open too.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int n;
            while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                bytesRead += n;
                onRead?.Invoke(bytesRead);
            }
            return true;
        }
        catch (Exception ex)
        {
            reason = "could not read entire local file: " + ex.Message;
            return false;
        }
    }

    static void TryFlushToDisk(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            // Best effort on the staging file; verification still reads every byte.
        }
    }

    static void MoveIntoPlace(string source, string destination)
    {
        WithSharingRetry(() =>
        {
            if (File.Exists(destination))
                throw new IOException($"destination already exists: {destination}");

            File.Move(source, destination);
        });
    }

    static void WithSharingRetry(Action action)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (IsSharingViolation(ex) && attempt < 7)
            {
                last = ex;
                Thread.Sleep(50 * (attempt + 1));
            }
        }

        throw last ?? new IOException("sharing violation");
    }

    static bool IsSharingViolation(Exception ex) =>
        ex is IOException && (
            ex.HResult == unchecked((int)0x80070020) || // ERROR_SHARING_VIOLATION
            ex.HResult == unchecked((int)0x80070021) || // ERROR_LOCK_VIOLATION
            IsSharingViolationMessage(ex.Message));

    static bool IsSharingViolationMessage(string? message) =>
        !string.IsNullOrEmpty(message) &&
        message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase);

    static string DeleteFromPhone(
        MediaDevice device,
        MediaFileInfo file,
        Dictionary<string, string> aaeByStem,
        bool deleteAaeSidecar)
    {
        device.DeleteFile(file.FullName);

        if (!deleteAaeSidecar)
            return "";

        var stem = StemKey(file.FullName);
        if (!aaeByStem.Remove(stem, out var aaePath))
            return "";

        try
        {
            device.DeleteFile(aaePath);
            return " + .AAE";
        }
        catch (Exception ex)
        {
            return $" (media deleted; .AAE left: {ex.Message})";
        }
    }

    static string StemKey(string fullName)
    {
        var normalized = fullName.Replace('/', '\\').TrimEnd('\\');
        var dir = Path.GetDirectoryName(normalized) ?? "";
        var stem = Path.GetFileNameWithoutExtension(normalized);
        return string.IsNullOrEmpty(dir) ? stem : $@"{dir}\{stem}";
    }

    static ItemOutcome FailItem(string sourceName, string reason) =>
        new(ItemKind.Failed, $"FAIL  {sourceName}: {reason} - left on phone", false);

    static List<MediaDevice> GetDevices()
    {
        var found = MediaDeviceManager.Instance.GetDevices() ?? Enumerable.Empty<MediaDevice>();
        return found.Where(static d => d is not null).ToList()!;
    }

    static MediaDevice? SelectDevice(List<MediaDevice> devices, string? nameFilter)
    {
        if (!string.IsNullOrWhiteSpace(nameFilter))
        {
            return devices.FirstOrDefault(d =>
                (d.FriendlyName?.Contains(nameFilter, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (d.Description?.Contains(nameFilter, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        var apple = devices.Where(LooksLikeIphone).ToList();
        if (apple.Count == 1)
            return apple[0];
        if (apple.Count > 1)
        {
            Console.WriteLine("Multiple iPhone-like devices; pass --device:");
            foreach (var d in apple)
                Console.WriteLine($"  - {d.FriendlyName}");
            return null;
        }

        if (devices.Count == 1)
            return devices[0];

        return null;
    }

    static bool LooksLikeIphone(MediaDevice device)
    {
        var blob = $"{device.FriendlyName} {device.Description} {device.Manufacturer}";
        return blob.Contains("iphone", StringComparison.OrdinalIgnoreCase)
            || blob.Contains("apple", StringComparison.OrdinalIgnoreCase)
            || blob.Contains("ipad", StringComparison.OrdinalIgnoreCase);
    }

    static List<string> FindScanRoots(MediaDevice device)
    {
        var roots = new List<string>();
        try
        {
            foreach (var drive in device.GetDrives())
            {
                var path = drive.RootDirectory?.FullName;
                if (!string.IsNullOrWhiteSpace(path))
                    roots.Add(path);
            }
        }
        catch
        {
            // Fall through to a folder search.
        }

        if (roots.Count == 0)
        {
            var internalStorage = FindDirectoriesNamed(device, "Internal Storage");
            if (internalStorage.Count > 0)
                roots.AddRange(internalStorage);
        }

        if (roots.Count == 0)
            roots.AddRange(FindDirectoriesNamed(device, "DCIM"));

        if (roots.Count == 0)
            roots.Add(@"\");

        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    static List<string> FindDirectoriesNamed(MediaDevice device, string folderName)
    {
        var found = new List<string>();
        var queue = new Queue<string>();
        queue.Enqueue(@"\");

        var visited = 0;
        while (queue.Count > 0 && visited < 200)
        {
            var path = queue.Dequeue();
            visited++;

            foreach (var name in SafeEnumerate(device, path))
            {
                var child = path == @"\" ? $@"\{name}" : $@"{path}\{name}";
                if (name.Equals(folderName, StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(child);
                    continue;
                }

                if (found.Count == 0 && Depth(child) <= 4)
                    queue.Enqueue(child);
            }
        }

        return found;
    }

    static void CollectMedia(
        MediaDevice device,
        string path,
        int depth,
        Options options,
        List<MediaFileInfo> media,
        Dictionary<string, string> aaeByStem,
        ref int skippedAae,
        Action<int>? onMediaFound = null)
    {
        if (depth > 12)
            return;

        MediaDirectoryInfo dir;
        try
        {
            dir = device.GetDirectoryInfo(path);
        }
        catch (Exception ex)
        {
            Progress.ClearLine();
            Console.WriteLine($"Skipping unreadable path {path}: {ex.Message}");
            return;
        }

        IEnumerable<MediaFileInfo> files;
        try
        {
            files = dir.EnumerateFiles().ToList();
        }
        catch (Exception ex)
        {
            Progress.ClearLine();
            Console.WriteLine($"Failed listing files in {path}: {ex.Message}");
            files = Array.Empty<MediaFileInfo>();
        }

        foreach (var file in files)
        {
            var ext = Path.GetExtension(file.Name ?? "");
            if (ext.Equals(".aae", StringComparison.OrdinalIgnoreCase))
            {
                aaeByStem[StemKey(file.FullName)] = file.FullName;
                skippedAae++;
                continue;
            }

            if (options.Extensions.Contains(ext))
            {
                media.Add(file);
                onMediaFound?.Invoke(media.Count);
            }
        }

        IEnumerable<MediaDirectoryInfo> children;
        try
        {
            children = dir.EnumerateDirectories().ToList();
        }
        catch (Exception ex)
        {
            Progress.ClearLine();
            Console.WriteLine($"Failed listing folders in {path}: {ex.Message}");
            return;
        }

        foreach (var child in children)
        {
            if (string.IsNullOrWhiteSpace(child.FullName))
                continue;
            CollectMedia(device, child.FullName, depth + 1, options, media, aaeByStem, ref skippedAae, onMediaFound);
        }
    }

    static IEnumerable<string> SafeEnumerate(MediaDevice device, string path)
    {
        try
        {
            var dir = device.GetDirectoryInfo(path);
            return dir.EnumerateDirectories()
                .Select(d => d.Name)
                .Concat(dir.EnumerateFiles().Select(f => f.Name))
                .Where(static n => !string.IsNullOrEmpty(n))
                .ToList()!;
        }
        catch
        {
            try
            {
                var dir = device.GetDirectoryInfo(path);
                return dir.EnumerateDirectories().Select(d => d.Name).Where(static n => n is not null).ToList()!;
            }
            catch
            {
                return Array.Empty<string>();
            }
        }
    }

    static int Depth(string path) =>
        path.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;

    static DateTime DeviceSortDate(MediaFileInfo file) =>
        AsDate(file.DateAuthored) ?? AsDate(file.LastWriteTime) ?? DateTime.MaxValue;

    static DateTime? AsDate(DateTime? value) =>
        value is DateTime dt && IsSane(dt) ? dt : null;

    static bool IsSane(DateTime dt) => dt.Year is >= 1970 and <= 2100 && dt.Year <= DateTime.Now.Year + 1;

    static long ToInt64(ulong length) =>
        length > long.MaxValue ? 0 : (long)length;

    static bool IsJpeg(string ext) =>
        ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);

    static bool IsWebp(string ext) =>
        ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);

    static bool IsStillImage(string ext) =>
        ext.Equals(".heic", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".heif", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".dng", StringComparison.OrdinalIgnoreCase);

    static bool ContentMatches(string path, string ext, out string reason)
    {
        reason = "";
        byte[] head;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            head = new byte[32];
            var read = stream.Read(head, 0, head.Length);
            if (read < head.Length)
                Array.Resize(ref head, read);
        }
        catch (Exception ex)
        {
            reason = "could not read local file: " + ex.Message;
            return false;
        }

        var actual = DetectFamily(head);
        var expected = ExpectedFamily(ext);
        if (actual is null)
        {
            reason = $"unrecognized content for {ext}";
            return false;
        }

        if (FamiliesCompatible(expected, actual))
            return true;

        reason = $"content mismatch: extension {ext} but file looks like {actual}";
        return false;
    }

    static string? DetectFamily(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
            return "jpeg";
        if (head.Length >= 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47)
            return "png";
        if (head.Length >= 12 &&
            head[0] == (byte)'R' && head[1] == (byte)'I' && head[2] == (byte)'F' && head[3] == (byte)'F' &&
            head[8] == (byte)'W' && head[9] == (byte)'E' && head[10] == (byte)'B' && head[11] == (byte)'P')
            return "webp";
        if (head.Length >= 4 &&
            ((head[0] == (byte)'I' && head[1] == (byte)'I') || (head[0] == (byte)'M' && head[1] == (byte)'M')))
            return "tiff";
        if (head.Length >= 12 && head[4] == (byte)'f' && head[5] == (byte)'t' && head[6] == (byte)'y' && head[7] == (byte)'p')
        {
            var brand = Encoding.ASCII.GetString(head.Slice(8, 4));
            if (brand is "heic" or "heix" or "hevc" or "heif" or "mif1" or "msf1" or "heim" or "heis" or "avci")
                return "heif";
            if (brand is "qt  ")
                return "quicktime";
            return "mp4";
        }

        if (head.Length >= 5 && (head[0] == (byte)'<' || (head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)))
            return "xml";
        if (head.Length >= 6 && Encoding.ASCII.GetString(head[..6]) == "bplist")
            return "xml";
        return null;
    }

    static string ExpectedFamily(string ext) => ext.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "jpeg",
        ".png" => "png",
        ".webp" => "webp",
        ".heic" or ".heif" => "heif",
        ".dng" or ".tif" or ".tiff" => "tiff",
        ".mov" => "video",
        ".mp4" or ".m4v" => "video",
        ".aae" => "xml",
        _ => "any",
    };

    static bool TryConvertWebpToJpeg(string inputPath, string outputPath, out string error)
    {
        error = "";
        try
        {
            using var bitmap = SKBitmap.Decode(inputPath);
            if (bitmap is null)
            {
                error = "could not decode webp";
                return false;
            }

            // Composite onto white so transparency does not become black in JPEG.
            var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            using var flat = new SKBitmap(info);
            using (var canvas = new SKCanvas(flat))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(bitmap, 0, 0);
            }

            using var image = SKImage.FromBitmap(flat);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
            if (data is null || data.Size == 0)
            {
                error = "jpeg encode failed";
                return false;
            }

            using var output = File.Create(outputPath);
            data.SaveTo(output);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    static bool FamiliesCompatible(string expected, string actual)
    {
        if (expected == "any")
            return actual is not "xml";
        if (expected == "video")
            return actual is "quicktime" or "mp4";
        return expected == actual;
    }

    static DateTime? ReadTakenDate(string path)
    {
        IReadOnlyList<MetadataExtractor.Directory> directories;
        try
        {
            directories = MetadataExtractor.ImageMetadataReader.ReadMetadata(path);
        }
        catch
        {
            return null;
        }

        foreach (var sub in directories.OfType<ExifSubIfdDirectory>())
        {
            if (TryExifDate(sub, ExifDirectoryBase.TagDateTimeOriginal, out var original))
                return original;
            if (TryExifDate(sub, ExifDirectoryBase.TagDateTimeDigitized, out var digitized))
                return digitized;
        }

        DateTime? created = null;
        foreach (var dir in directories)
        {
            foreach (var tag in dir.Tags)
            {
                if (string.IsNullOrWhiteSpace(tag.Name) || string.IsNullOrWhiteSpace(tag.Description))
                    continue;
                if (tag.Name.Equals("Creation Date", StringComparison.OrdinalIgnoreCase) &&
                    TryParseLoose(tag.Description, out var apple))
                    return apple;
                if (created is null &&
                    (tag.Name.Equals("Created", StringComparison.OrdinalIgnoreCase) ||
                     tag.Name.Equals("Date/Time Original", StringComparison.OrdinalIgnoreCase)) &&
                    TryParseLoose(tag.Description, out var other))
                    created = other;
            }
        }

        return created;
    }

    static bool TryExifDate(ExifSubIfdDirectory directory, int tag, out DateTime value)
    {
        value = default;
        return MetadataExtractor.DirectoryExtensions.TryGetDateTime(directory, tag, out value) && IsSane(value);
    }

    static bool TryParseLoose(string text, out DateTime value)
    {
        value = default;
        text = text.Trim();
        string[] formats =
        [
            "yyyy:MM:dd HH:mm:ss",
            "yyyy-MM-ddTHH:mm:ssK",
            "yyyy-MM-ddTHH:mm:ss.FFFK",
            "yyyy-MM-dd HH:mm:ss",
            "ddd MMM dd HH:mm:ss yyyy",
            "ddd MMM d HH:mm:ss yyyy",
        ];
        if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out value) && IsSane(value))
            return true;
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out value) && IsSane(value))
            return true;
        return false;
    }

    static int ReadOrientation(string path)
    {
        try
        {
            var directories = MetadataExtractor.ImageMetadataReader.ReadMetadata(path);
            var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
            if (ifd0 != null && MetadataExtractor.DirectoryExtensions.TryGetInt32(ifd0, ExifDirectoryBase.TagOrientation, out var value))
                return value;
        }
        catch
        {
            return 1;
        }

        return 1;
    }

    static bool TryLosslessRotate(string source, string dest, int orientation, out string error, out bool usedTrim)
    {
        usedTrim = false;
        error = "";
        var exe = JpegTranPath();
        if (exe is null)
        {
            error = "jpegtran.exe was not found next to the app";
            return false;
        }

        if (!RunJpegTran(exe, source, dest, orientation, perfect: true, trim: false, out error))
        {
            var perfectFailed = error.Contains("not perfect", StringComparison.OrdinalIgnoreCase) ||
                                error.Contains("transformation", StringComparison.OrdinalIgnoreCase);
            if (File.Exists(dest))
            {
                try { File.Delete(dest); } catch { /* ignore */ }
            }

            if (!perfectFailed ||
                !RunJpegTran(exe, source, dest, orientation, perfect: false, trim: true, out error))
            {
                if (File.Exists(dest))
                {
                    try { File.Delete(dest); } catch { /* ignore */ }
                }

                return false;
            }

            usedTrim = true;
        }

        var after = ReadOrientation(dest);
        if (after is >= 2 and <= 8)
        {
            if (!ResetExifOrientation(dest) || ReadOrientation(dest) is >= 2 and <= 8)
            {
                error = "rotated pixels but could not clear the EXIF orientation tag";
                try { File.Delete(dest); } catch { /* ignore */ }
                return false;
            }
        }

        return true;
    }

    static bool RunJpegTran(
        string exe,
        string source,
        string dest,
        int orientation,
        bool perfect,
        bool trim,
        out string error)
    {
        error = "";
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("-copy");
        psi.ArgumentList.Add("all");
        if (perfect)
            psi.ArgumentList.Add("-perfect");
        if (trim)
            psi.ArgumentList.Add("-trim");

        switch (orientation)
        {
            case 2:
                psi.ArgumentList.Add("-flip");
                psi.ArgumentList.Add("horizontal");
                break;
            case 3:
                psi.ArgumentList.Add("-rotate");
                psi.ArgumentList.Add("180");
                break;
            case 4:
                psi.ArgumentList.Add("-flip");
                psi.ArgumentList.Add("vertical");
                break;
            case 5:
                psi.ArgumentList.Add("-transpose");
                break;
            case 6:
                psi.ArgumentList.Add("-rotate");
                psi.ArgumentList.Add("90");
                break;
            case 7:
                psi.ArgumentList.Add("-transverse");
                break;
            case 8:
                psi.ArgumentList.Add("-rotate");
                psi.ArgumentList.Add("270");
                break;
            default:
                error = $"unsupported orientation {orientation}";
                return false;
        }

        psi.ArgumentList.Add("-outfile");
        psi.ArgumentList.Add(dest);
        psi.ArgumentList.Add(source);

        using var process = Process.Start(psi);
        if (process is null)
        {
            error = "could not start jpegtran";
            return false;
        }

        if (!process.WaitForExit(120_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            error = "jpegtran timed out";
            return false;
        }

        var stderr = process.StandardError.ReadToEnd().Trim();
        if (process.ExitCode != 0 || !File.Exists(dest) || new FileInfo(dest).Length == 0)
        {
            error = string.IsNullOrWhiteSpace(stderr) ? $"jpegtran exited {process.ExitCode}" : stderr;
            return false;
        }

        return true;
    }

    static string? JpegTranPath()
    {
        // Prefer a sidecar jpegtran.exe during local `dotnet run` / non-embedded builds.
        foreach (var dir in new[] { Path.GetDirectoryName(Environment.ProcessPath), AppContext.BaseDirectory })
        {
            if (string.IsNullOrEmpty(dir))
                continue;
            var path = Path.Combine(dir, "jpegtran.exe");
            if (File.Exists(path))
                return path;
        }

        return ExtractEmbeddedJpegTran();
    }

    static string? ExtractEmbeddedJpegTran()
    {
        try
        {
            using var resource = typeof(Program).Assembly.GetManifestResourceStream("jpegtran.exe");
            if (resource is null)
                return null;

            var dest = Path.Combine(Path.GetTempPath(), "shoebox-jpegtran.exe");
            if (File.Exists(dest) && new FileInfo(dest).Length == resource.Length)
                return dest;

            var temp = dest + ".tmp";
            using (var output = File.Create(temp))
                resource.CopyTo(output);
            File.Move(temp, dest, overwrite: true);
            return dest;
        }
        catch
        {
            return null;
        }
    }

    static bool ResetExifOrientation(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
            return false;

        var i = 2;
        while (i + 4 < bytes.Length)
        {
            if (bytes[i] != 0xFF)
                return false;
            var marker = bytes[i + 1];
            if (marker == 0xDA || marker == 0xD9)
                break;
            if (marker == 0x00 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD9))
            {
                i += 2;
                continue;
            }

            var len = (bytes[i + 2] << 8) | bytes[i + 3];
            if (len < 2 || i + 2 + len > bytes.Length)
                return false;
            if (marker == 0xE1)
            {
                var start = i + 4;
                if (start + 6 < bytes.Length &&
                    bytes[start] == (byte)'E' && bytes[start + 1] == (byte)'x' &&
                    bytes[start + 2] == (byte)'i' && bytes[start + 3] == (byte)'f' &&
                    bytes[start + 4] == 0 && bytes[start + 5] == 0 &&
                    PatchOrientation(bytes, start + 6, i + 2 + len))
                {
                    File.WriteAllBytes(path, bytes);
                    return true;
                }
            }

            i += 2 + len;
        }

        return false;
    }

    static bool PatchOrientation(byte[] data, int tiff, int end)
    {
        if (tiff + 8 > end)
            return false;
        bool little;
        if (data[tiff] == (byte)'I' && data[tiff + 1] == (byte)'I')
            little = true;
        else if (data[tiff] == (byte)'M' && data[tiff + 1] == (byte)'M')
            little = false;
        else
            return false;

        ushort Read16(int o) => little
            ? (ushort)(data[o] | (data[o + 1] << 8))
            : (ushort)((data[o] << 8) | data[o + 1]);
        uint Read32(int o) => little
            ? (uint)(data[o] | (data[o + 1] << 8) | (data[o + 2] << 16) | (data[o + 3] << 24))
            : (uint)((data[o] << 24) | (data[o + 1] << 16) | (data[o + 2] << 8) | data[o + 3]);
        void Write16(int o, ushort v)
        {
            if (little)
            {
                data[o] = (byte)v;
                data[o + 1] = (byte)(v >> 8);
            }
            else
            {
                data[o] = (byte)(v >> 8);
                data[o + 1] = (byte)v;
            }
        }

        if (Read16(tiff + 2) != 42)
            return false;
        var ifd = tiff + (int)Read32(tiff + 4);
        if (ifd < tiff || ifd + 2 > end)
            return false;
        var count = Read16(ifd);
        for (var e = 0; e < count; e++)
        {
            var entry = ifd + 2 + (e * 12);
            if (entry + 12 > end)
                return false;
            var tag = Read16(entry);
            var type = Read16(entry + 2);
            var cnt = Read32(entry + 4);
            if (tag == 0x0112 && type == 3 && cnt == 1)
            {
                Write16(entry + 8, 1);
                data[entry + 10] = 0;
                data[entry + 11] = 0;
                return true;
            }
        }

        return false;
    }

    static Options ParseOptions(string[] args)
    {
        var options = new Options
        {
            Destination = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                "Shoebox"),
        };

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--dest":
                case "-o":
                    options.Destination = RequireValue(args, ref i, arg);
                    break;
                case "--device":
                case "-d":
                    options.Device = RequireValue(args, ref i, arg);
                    break;
                case "--dry-run":
                    options.DryRun = true;
                    break;
                case "--verbose":
                case "-v":
                    options.Verbose = true;
                    break;
                case "--no-delete":
                    options.DeleteFromDevice = false;
                    break;
                case "--no-rotate":
                    options.NoRotate = true;
                    break;
                case "--non-interactive":
                    options.NonInteractive = true;
                    break;
                case "--ext":
                    options.Extensions = RequireValue(args, ref i, arg)
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(e => e.StartsWith('.') ? e : "." + e)
                        .Select(e => e.ToLowerInvariant())
                        .Where(e => !e.Equals(".aae", StringComparison.OrdinalIgnoreCase))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{arg}'");
            }
        }

        return options;
    }

    static string RequireValue(string[] args, ref int i, string flag)
    {
        if (i + 1 >= args.Length)
            throw new ArgumentException($"Missing value for {flag}");
        return args[++i];
    }

    static bool IsHelp(string value) =>
        value is "-h" or "--help" or "/?" or "help";

    static bool IsVersion(string value) =>
        value is "--version" or "-V" or "version";

    static string AppVersion =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(Program).Assembly.GetName().Version?.ToString(3)
        ?? "unknown";

    static void PrintVersion() =>
        Console.WriteLine($"shoebox {AppVersion}");

    static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        PrintHelp();
        return 1;
    }

    static void PrintHelp()
    {
        Console.WriteLine("""
            shoebox - copy photos and videos from a connected iPhone

            Usage:
              shoebox transfer [options]
              shoebox devices
              shoebox --version

            Commands:
              transfer              Import from the phone (required to copy)
              devices               List portable devices Windows can see (iphone-like marked)

            Options:
              --dest, -o <path>     Import folder (default: Pictures\Shoebox)
              --device, -d <name>   Substring match on device friendly name
              --ext <list>          Comma extensions (default: jpg,jpeg,heic,heif,png,dng,webp,mov,mp4,m4v)
              --no-delete           Copy only; leave files on the phone (default is delete after a verified copy)
              --no-rotate           Do not rotate JPEGs (default: lossless EXIF rotate)
              --dry-run             Show what would copy; write and delete nothing
              --verbose, -v         Log skipped files
              --non-interactive     Do not wait for Enter after the run (scripts/CI)

            Layout: {import folder}/yyyy-mm-dd/yyyy-mm-dd-hhiiss-<crc32>.ext  (all lowercase)
            CRC-32 is of the verified local bytes. Same content reuses the same name and is skipped.
            Date taken is used for the day folder and filename; falls back to date modified.

            .AAE sidecars are never transferred. After a photo/video is verified and deleted, its matching
            .AAE is removed from the phone too. WebP files are converted to JPEG on import.

            Integrity: each file is staged under %TEMP%, size/type checked, fully read, then moved into the
            import folder and verified again. Only then is that item deleted from the phone. Any failure
            reports an error and leaves that item on the phone; other files continue.
            Photos and videos are taken from the whole Internal Storage, not only the DCIM folder.

            Examples:
              shoebox devices
              shoebox transfer --dest "C:\Users\Default User\Pictures" --dry-run
              shoebox transfer --dest "C:\Users\Default User\Pictures\Shoebox" -v
              shoebox transfer --no-delete --non-interactive
            """);
    }

    static int SelfCheck()
    {
        var failures = new List<string>();
        void Check(bool ok, string message)
        {
            if (!ok)
                failures.Add(message);
        }

        var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "shoebox-selfcheck-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var stamp = new DateTime(2020, 1, 2, 14, 30, 22);
            Directory.CreateDirectory(Path.Combine(temp, "2020-01-02"));
            var crcA = ComputeCrc32HexFromBytes("aaa"u8.ToArray());
            var crcB = ComputeCrc32HexFromBytes("bbb"u8.ToArray());
            Check(crcA.Length == 8 && crcA == crcA.ToLowerInvariant(), "crc32 hex should be 8 lowercase chars");
            Check(crcA != crcB, "different bytes should produce different crc32");

            var names = new NameAllocator(temp);
            var (folder1, name1, exists1) = names.Resolve(stamp, ".JPG", crcA);
            Check(!exists1 && folder1 == "2020-01-02" && name1 == $"2020-01-02-143022-{crcA}.jpg",
                $"first name should include crc32, got {folder1}/{name1} exists={exists1}");
            File.WriteAllText(Path.Combine(temp, folder1, name1), "aaa");

            var names2 = new NameAllocator(temp);
            var (_, nameAgain, existsAgain) = names2.Resolve(stamp, ".jpg", crcA);
            Check(existsAgain && nameAgain == name1,
                $"same content should report already exists, got {nameAgain} exists={existsAgain}");
            var (folderB, nameB, existsB) = names2.Resolve(stamp, ".jpg", crcB);
            Check(!existsB && folderB == "2020-01-02" && nameB == $"2020-01-02-143022-{crcB}.jpg",
                $"different content same second should use its own crc32, got {folderB}/{nameB}");
            Check(names2.PreviewPattern(new DateTime(2021, 5, 6, 9, 8, 7), ".PNG") ==
                  Path.Combine("2021-05-06", "2021-05-06-090807-<crc32>.png"),
                "preview pattern should use date folder, HHmmss, crc32 placeholder, and lowercase");
            Check(name1 == name1.ToLowerInvariant() && name1.EndsWith(".jpg", StringComparison.Ordinal),
                "generated names must be lowercase including extension");

            var line = Progress.Format("[1/2 0%] IMG.MOV", "copying", 512 << 20, 1 << 30,
                TimeSpan.FromSeconds(16), TimeSpan.Zero, 200);
            Check(line.Contains("50% 512.0 MB/1.00 GB  32.0 MB/s  ETA 0:16"), "progress line: " + line);
            var stalled = Progress.Format("IMG.MOV", "copying", 0, 1 << 20,
                TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(9), 200);
            Check(stalled.EndsWith("no data for 0:09", StringComparison.Ordinal), "stalled line: " + stalled);
            using (var sink = new MemoryStream())
            {
                var seen = 0L;
                using (var counter = new CountingStream(sink, n => seen = n))
                    new MemoryStream(new byte[200_000]).CopyTo(counter);
                Check(seen == 200_000 && sink.Length == 200_000, "counting stream should pass through and count");
            }

            var jpegTran = JpegTranPath();
            Check(jpegTran is not null && File.Exists(jpegTran), "jpegtran.exe should resolve (sidecar or embedded)");

            var jpeg = Convert.FromBase64String(SampleJpegBase64);
            Check(DetectFamily(jpeg) == "jpeg", "sample should detect as jpeg");
            Check(!FamiliesCompatible("video", "jpeg"), "jpeg bytes must not count as video");
            Check(FamiliesCompatible("video", "quicktime") && FamiliesCompatible("video", "mp4"), "video family");
            Check(!FamiliesCompatible("heif", "jpeg"), "heif must not accept jpeg");

            var good = Path.Combine(temp, "good.jpg");
            File.WriteAllBytes(good, jpeg);
            Check(TryVerifyLocalBytes(good, ".jpg", jpeg.Length, out _), "valid jpeg should verify");
            Check(!TryVerifyLocalBytes(good, ".jpg", jpeg.Length + 1, out _), "size mismatch should fail verification");
            Check(!TryVerifyLocalBytes(good, ".mov", jpeg.Length, out _), "jpeg bytes as .mov should fail verification");
            var empty = Path.Combine(temp, "empty.jpg");
            File.WriteAllBytes(empty, Array.Empty<byte>());
            Check(!TryVerifyLocalBytes(empty, ".jpg", 0, out _), "empty file should fail verification");

            var webpPath = Path.Combine(temp, "sample.webp");
            var webpJpg = Path.Combine(temp, "sample-from-webp.jpg");
            using (var bmp = new SKBitmap(new SKImageInfo(8, 8, SKColorType.Rgba8888, SKAlphaType.Opaque)))
            {
                bmp.Erase(SKColors.CornflowerBlue);
                using var image = SKImage.FromBitmap(bmp);
                using var data = image.Encode(SKEncodedImageFormat.Webp, 90);
                Check(data is not null && data.Size > 0, "could not encode sample webp");
                if (data is not null && data.Size > 0)
                {
                    using var output = File.Create(webpPath);
                    data.SaveTo(output);
                }
            }
            if (File.Exists(webpPath))
            {
                var webpHead = File.ReadAllBytes(webpPath);
                Check(DetectFamily(webpHead) == "webp", "sample webp should detect as webp");
                Check(TryVerifyLocalBytes(webpPath, ".webp", webpHead.Length, out _), "valid webp should verify");
                Check(TryConvertWebpToJpeg(webpPath, webpJpg, out var webpError), "webp->jpeg failed: " + webpError);
                Check(TryVerifyLocalBytes(webpJpg, ".jpg", null, out _), "converted webp should verify as jpeg");
            }

            var src = Path.Combine(temp, "in.jpg");
            var dst = Path.Combine(temp, "out.jpg");
            var withExif = InsertOrientation(jpeg, 6);
            File.WriteAllBytes(src, withExif);
            Check(ReadOrientation(src) == 6, "injected orientation should read as 6");
            Check(TryLosslessRotate(src, dst, 6, out var rotateError, out _), "lossless rotate failed: " + rotateError);
            if (File.Exists(dst))
            {
                Check(ReadOrientation(dst) is 0 or 1, "orientation after rotate should be normal, was " + ReadOrientation(dst));
                Check(ContentMatches(dst, ".jpg", out _), "rotated file should still be jpeg");
                var dirs = MetadataExtractor.ImageMetadataReader.ReadMetadata(dst);
                var jpegDir = dirs.OfType<MetadataExtractor.Formats.Jpeg.JpegDirectory>().FirstOrDefault();
                if (jpegDir != null &&
                    MetadataExtractor.DirectoryExtensions.TryGetInt32(jpegDir, MetadataExtractor.Formats.Jpeg.JpegDirectory.TagImageWidth, out var w) &&
                    MetadataExtractor.DirectoryExtensions.TryGetInt32(jpegDir, MetadataExtractor.Formats.Jpeg.JpegDirectory.TagImageHeight, out var h))
                {
                    Check(w == 16 && h == 32, $"rotated dimensions should be 16x32, was {w}x{h}");
                }
                else
                {
                    failures.Add("could not read rotated jpeg dimensions");
                }
            }
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { /* ignore */ }
        }

        if (failures.Count == 0)
        {
            Console.WriteLine("self-check ok");
            return 0;
        }

        Console.Error.WriteLine("self-check failed:");
        foreach (var failure in failures)
            Console.Error.WriteLine("  " + failure);
        return 1;
    }

    static byte[] InsertOrientation(byte[] jpeg, ushort orientation)
    {
        // APP1 Exif with a single IFD0 Orientation tag, little-endian.
        var tiff = new byte[]
        {
            (byte)'I', (byte)'I', 0x2A, 0x00,
            0x08, 0x00, 0x00, 0x00,
            0x01, 0x00,
            0x12, 0x01, 0x03, 0x00,
            0x01, 0x00, 0x00, 0x00,
            (byte)orientation, (byte)(orientation >> 8), 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
        };
        var payloadLen = 6 + tiff.Length;
        var app1 = new byte[2 + 2 + payloadLen];
        app1[0] = 0xFF;
        app1[1] = 0xE1;
        var len = payloadLen + 2;
        app1[2] = (byte)(len >> 8);
        app1[3] = (byte)len;
        Encoding.ASCII.GetBytes("Exif\0\0").CopyTo(app1, 4);
        tiff.CopyTo(app1, 10);

        var result = new byte[2 + app1.Length + (jpeg.Length - 2)];
        result[0] = 0xFF;
        result[1] = 0xD8;
        app1.CopyTo(result, 2);
        Buffer.BlockCopy(jpeg, 2, result, 2 + app1.Length, jpeg.Length - 2);
        return result;
    }

    enum ItemKind { Copied, Skipped, Failed }

    sealed record ItemOutcome(ItemKind Kind, string Message, bool Deleted, bool Problem = false);

    sealed class Options
    {
        public string Destination { get; set; } = "";
        public string? Device { get; set; }
        public bool DryRun { get; set; }
        public bool Verbose { get; set; }
        public bool DeleteFromDevice { get; set; } = true;
        public bool NoRotate { get; set; }
        public bool NonInteractive { get; set; }
        public HashSet<string> Extensions { get; set; } = new(DefaultExtensions, StringComparer.OrdinalIgnoreCase);
    }

    static string ComputeCrc32Hex(string path, Action<long>? onRead = null)
    {
        var crc = new Crc32();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[1024 * 1024];
        var total = 0L;
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            crc.Append(buffer.AsSpan(0, n));
            total += n;
            onRead?.Invoke(total);
        }
        return Convert.ToHexString(crc.GetCurrentHash()).ToLowerInvariant();
    }

    static string ComputeCrc32HexFromBytes(ReadOnlySpan<byte> data)
    {
        var hash = Crc32.Hash(data);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    sealed class NameAllocator
    {
        readonly string _destination;
        readonly HashSet<string> _claimed = new(StringComparer.OrdinalIgnoreCase);

        public NameAllocator(string destination) => _destination = destination;

        public string PreviewPattern(DateTime taken, string ext)
        {
            var folder = taken.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).ToLowerInvariant();
            var stamp = taken.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture).ToLowerInvariant();
            ext = ext.ToLowerInvariant();
            return Path.Combine(folder, $"{stamp}-<crc32>{ext}");
        }

        public (string Folder, string FileName, bool AlreadyExists) Resolve(DateTime taken, string ext, string crc32Hex)
        {
            var folder = taken.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).ToLowerInvariant();
            var stamp = taken.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture).ToLowerInvariant();
            ext = ext.ToLowerInvariant();
            crc32Hex = crc32Hex.ToLowerInvariant();
            var name = $"{stamp}-{crc32Hex}{ext}";
            var relative = Path.Combine(folder, name);
            var folderPath = Path.Combine(_destination, folder);
            var exists = _claimed.Contains(relative) || File.Exists(Path.Combine(folderPath, name));
            if (!exists)
                _claimed.Add(relative);
            return (folder, name, exists);
        }
    }
}
