// Builds the archives a user copies to a Linux or Mac computer:
//   dist/dpm-linux-<arch>.tar.gz   dpm, dpm.png, README.txt, install.sh
//   dist/dpm-macos-<arch>.tar.gz   DPM.app (a normal app bundle), "Install DPM.command", README.txt
// Windows has no Unix file permissions, so the archives are written entry by entry here with the
// permissions set explicitly (programs and scripts 0755, everything else 0644, owner root:root),
// and text files are stored with Unix line endings. Each archive is then read back and listed.
//
// Usage: dotnet run --project packaging/Pack -- <xplat folder> <version>
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

if (args.Length < 2) { Console.Error.WriteLine("usage: Pack <xplat folder> <version>"); return 2; }
string xplat = Path.GetFullPath(args[0]), version = args[1];
string publish = Path.Combine(xplat, "publish"), dist = Path.Combine(xplat, "dist"), pk = Path.Combine(xplat, "packaging");
Directory.CreateDirectory(dist);

const UnixFileMode Rw = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;                 // 0644
const UnixFileMode Rwx = Rw | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;                             // 0755
DateTimeOffset stamp = DateTimeOffset.UtcNow;
int made = 0;

byte[] Text(string path, Func<string, string>? change = null)
{
    string s = File.ReadAllText(path).Replace("\r\n", "\n").Replace("\r", "\n");
    if (change != null) s = change(s);
    return new UTF8Encoding(false).GetBytes(s);
}

void Write(string archive, List<(string Name, byte[]? Data, UnixFileMode Mode)> entries)
{
    string target = Path.Combine(dist, archive);
    using (var file = File.Create(target))
    using (var gz = new GZipStream(file, CompressionLevel.SmallestSize))
    using (var tar = new TarWriter(gz, TarEntryFormat.Pax, leaveOpen: false))
    {
        foreach (var (name, data, mode) in entries)
        {
            var e = new PaxTarEntry(data == null ? TarEntryType.Directory : TarEntryType.RegularFile, name)
            {
                Mode = mode, Uid = 0, Gid = 0, UserName = "root", GroupName = "root", ModificationTime = stamp,
            };
            if (data != null) e.DataStream = new MemoryStream(data);
            tar.WriteEntry(e);
        }
    }

    // Read it back: what a Linux or Mac "tar" will see.
    Console.WriteLine($"{archive}   {new FileInfo(target).Length / 1024.0 / 1024.0:F1} MB");
    using var back = new TarReader(new GZipStream(File.OpenRead(target), CompressionMode.Decompress));
    while (back.GetNextEntry() is { } e)
    {
        string kind = e.EntryType == TarEntryType.Directory ? "d" : "-";
        Console.WriteLine($"    {kind} {Convert.ToString((int)e.Mode, 8).PadLeft(4, '0')}  {e.Uid}:{e.Gid}  {e.Length,10}  {e.Name}");
        if (e.EntryType == TarEntryType.RegularFile && (e.Name.EndsWith(".sh") || e.Name.EndsWith(".command")))
        {
            using var ms = new MemoryStream();
            e.DataStream!.CopyTo(ms);
            byte[] script = ms.ToArray();
            if (script.Contains((byte)'\r')) throw new InvalidDataException(e.Name + " has Windows line endings");
            if (script.Length < 2 || script[0] != '#' || script[1] != '!') throw new InvalidDataException(e.Name + " does not start with #!");
            if ((e.Mode & UnixFileMode.UserExecute) == 0) throw new InvalidDataException(e.Name + " is not executable");
        }
    }
    made++;
}

foreach (string arch in new[] { "x64", "arm64" })
{
    // ----- Linux -----
    string bin = Path.Combine(publish, "linux-" + arch, "dpm");
    if (File.Exists(bin))
    {
        string root = $"dpm-linux-{arch}/";
        Write($"dpm-linux-{arch}.tar.gz", new()
        {
            (root, null, Rwx),
            (root + "dpm", File.ReadAllBytes(bin), Rwx),
            (root + "dpm.png", File.ReadAllBytes(Path.Combine(pk, "linux", "dpm.png")), Rw),
            (root + "install.sh", Text(Path.Combine(pk, "linux", "install.sh")), Rwx),
            (root + "README.txt", Text(Path.Combine(xplat, "README.txt")), Rw),
        });
    }
    else Console.WriteLine($"(no publish/linux-{arch}/dpm - skipped)");

    // ----- macOS -----
    bin = Path.Combine(publish, "osx-" + arch, "dpm");
    if (File.Exists(bin))
    {
        string root = $"dpm-macos-{arch}/", app = root + "DPM.app/";
        Write($"dpm-macos-{arch}.tar.gz", new()
        {
            (root, null, Rwx),
            (app, null, Rwx),
            (app + "Contents/", null, Rwx),
            (app + "Contents/Info.plist", Text(Path.Combine(pk, "macos", "Info.plist"), s => s.Replace("@VERSION@", version)), Rw),
            (app + "Contents/PkgInfo", "APPL????"u8.ToArray(), Rw),
            (app + "Contents/MacOS/", null, Rwx),
            (app + "Contents/MacOS/dpm", File.ReadAllBytes(bin), Rwx),
            (app + "Contents/Resources/", null, Rwx),
            (app + "Contents/Resources/DPM.icns", File.ReadAllBytes(Path.Combine(pk, "macos", "DPM.icns")), Rw),
            (root + "Install DPM.command", Text(Path.Combine(pk, "macos", "Install DPM.command")), Rwx),
            (root + "README.txt", Text(Path.Combine(xplat, "README.txt")), Rw),
        });
    }
    else Console.WriteLine($"(no publish/osx-{arch}/dpm - skipped)");
}
Console.WriteLine($"{made} archive(s) written to {dist}");
return made > 0 ? 0 : 1;
